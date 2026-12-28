#!/usr/bin/env bash
# Monta as imagens como a VPS (infra/docker-compose.yml), sobe o PostgreSQL, migra, sobe a api e exige /health 200 (P-780), com STAGING e
# PRODUÇÃO na mesma máquina, em dois clones, atrás do mesmo Traefik (M4-T45). Prova que um não alcança o outro: volume, redes, imagens e
# alias próprios, cada domínio na sua api, e derrubar um não mexe no outro.
# Roda no job `imagens` do ci-backend, ou numa máquina Linux de desenvolvimento com Docker e openssl: bash infra/ci-imagens.sh
# Tudo é descartável: senhas geradas na hora, projetos `limiar-ci` e `limiar-prod-ci`, e redes, volumes e contêineres apagados no fim.
# Nunca na VPS: recusa se uma das redes da borda já existe.
set -euo pipefail
cd "$(dirname "$0")"

for r in edge-limiar edge-limiar-prod; do
  if docker network inspect "$r" >/dev/null 2>&1; then
    echo "a rede $r já existe: há um Limiar ou uma borda nesta máquina, e este teste não mexe neles" >&2
    exit 2
  fi
done

TRAEFIK=$(sed -n 's/^TRAEFIK=//p' site/test-site.sh); PEBBLE=$(sed -n 's/^PEBBLE=//p' site/test-site.sh)
borda=limiar-ci-borda
tmp=$(mktemp -d)
redes=()

fim() {
  local rc=$? p
  trap - EXIT
  for p in limiar-ci:limiar limiar-prod-ci:limiar-prod; do
    [[ -f $tmp/${p#*:}/infra/.env ]] || continue
    cd "$tmp/${p#*:}/infra"
    if (( rc != 0 )); then
      echo "::group::${p%:*}: contêineres e logs (falhou com $rc)"
      docker compose -p "${p%:*}" ps -a || true
      docker compose -p "${p%:*}" logs --no-color --tail 200 || true
      echo "::endgroup::"
    fi
    # Os dois perfis: só `--profile migrate` desligaria o `db` do env, e o compose recusaria o projeto.
    docker compose -p "${p%:*}" --profile db --profile migrate down -v --remove-orphans >/dev/null 2>&1 || echo "AVISO: a limpeza de ${p%:*} falhou" >&2
  done
  cd /
  (( rc == 0 )) || docker logs --tail 30 "$borda" 2>&1 || true
  docker rm -f "$borda" "$borda-acme" >/dev/null 2>&1 || true
  for r in ${redes[@]+"${redes[@]}"}; do docker network rm "$r" >/dev/null || echo "AVISO: a rede $r ficou" >&2; done
  rm -rf "${tmp:?}"
  exit "$rc"
}
trap fim EXIT
falha() { echo "TESTE FALHOU: $*" >&2; exit 1; }

# Só o download se repete (o Docker Hub e o MCR já devolveram 502). Montar, migrar e conferir valem na primeira.
baixar() {
  local i
  for i in 1 2 3; do
    "$@" && return 0
    (( i == 3 )) || { echo "download falhou (tentativa $i de 3)"; sleep $(( i * 15 )); }
  done
  return 1
}

# Dois clones, como /srv/limiar e /srv/limiar-prod. Só o que é do git e do que está sendo testado (nada de bin/, obj/ nem .env).
for c in limiar limiar-prod; do
  mkdir "$tmp/$c"
  (cd .. && git -c safe.directory='*' ls-files -z --cached --others --exclude-standard backend infra | tar --null -T - -cf -) | tar -C "$tmp/$c" -xf -
done
# Todo comando passa pela conferência do ambiente, como na VPS.
staging() { (cd "$tmp/limiar/infra" && ./conferir-ambiente.sh docker compose "$@"); }
producao() { (cd "$tmp/limiar-prod/infra" && ./conferir-ambiente.sh docker compose "$@"); }

# Valores só desta execução. O staging sem nenhuma das variáveis novas: rede, alias e IPs são os padrões do compose.
segredos() {
  sed -E '/^(JWT_KEY|PLAYER_DIRECTORY_SECRET|DEVICE_PEPPER|POSTGRES_PASSWORD|LIMIAR_OWNER_PASSWORD|LIMIAR_APP_PASSWORD)=$/d'
  for v in JWT_KEY PLAYER_DIRECTORY_SECRET DEVICE_PEPPER; do echo "$v=$(openssl rand -hex 32)"; done
  for v in POSTGRES_PASSWORD LIMIAR_OWNER_PASSWORD LIMIAR_APP_PASSWORD; do echo "$v=$(openssl rand -hex 24)"; done
}
segredos > "$tmp/limiar/infra/.env" <<'EOF'
ASPNETCORE_ENVIRONMENT=Staging
LIMIAR_DOMAIN=staging.limiar.mastsoft.tech
COMPOSE_PROJECT_NAME=limiar-ci
COMPOSE_PROFILES=db
LIMIAR_API_IMAGE=limiar-api:ci
LIMIAR_MIGRATE_IMAGE=limiar-migrate:ci
EOF
# A produção é o modelo versionado; só o nome do projeto e a etiqueta das imagens são os do teste.
sed -e 's/^COMPOSE_PROJECT_NAME=.*/COMPOSE_PROJECT_NAME=limiar-prod-ci/' -e 's/^\(LIMIAR_.*_IMAGE=.*\):local$/\1:ci/' .env.producao.example |
  segredos > "$tmp/limiar-prod/infra/.env"

# As imagens base presas por digest, tiradas dos próprios Dockerfiles, a do postgres do compose e as da borda.
bases=$(sed -n 's/^FROM \([^ ]*@sha256:[^ ]*\).*/\1/p' ../backend/Dockerfile postgres/migrate/Dockerfile | sort -u)
for imagem in $bases "$TRAEFIK" "$PEBBLE"; do baixar docker pull --quiet "$imagem"; done
baixar staging pull --quiet postgres

echo "== imagens"
staging build api migrate
producao build api migrate      # o mesmo código: sai do cache, com o nome e o rótulo da produção

# Na VPS, a borda cria a primeira, e o roteiro "Montar a produção", a segunda.
docker network create --subnet 10.89.10.0/24 --ip-range 10.89.10.128/25 edge-limiar >/dev/null; redes+=(edge-limiar)
docker network create --subnet 10.89.20.0/24 --ip-range 10.89.20.128/25 edge-limiar-prod >/dev/null; redes+=(edge-limiar-prod)

subir() { # staging | producao
  "$1" up -d --wait --wait-timeout 90 postgres
  "$1" run --rm -T migrate </dev/null
  "$1" up -d --wait --wait-timeout 90 api
}
echo "== staging: postgres, migração e api"
subir staging
echo "== produção: postgres, migração e api, com o staging no ar"
subir producao

saude() { # de fora do contêiner, pelo IP fixo da api, como a borda chega nela
  curl --silent --noproxy '*' --max-time 10 --output /dev/null --write-out '%{http_code}' "http://$1:8080/health" || true
}
[[ $(saude 10.89.10.10) == 200 ]] || falha "/health do staging"
[[ $(saude 10.89.20.10) == 200 ]] || falha "/health da produção"
echo "/health respondeu 200 nos dois"

echo "== nada em comum"
retrato() { # staging | producao: imagem, rede, alias da borda e volume dos contêineres de verdade, um por linha
  local api pg; api=$("$1" ps -q api); pg=$("$1" ps -q postgres)
  docker inspect "$api" --format '{{println .Image}}{{println .Config.Image}}{{range $n, $r := .NetworkSettings.Networks}}{{println $n}}{{end}}'
  docker inspect "$api" --format '{{range $n, $r := .NetworkSettings.Networks}}{{range $r.Aliases}}{{println .}}{{end}}{{end}}' | grep -x 'limiar.*'
  docker inspect "$pg" --format '{{range .Mounts}}{{if eq .Type "volume"}}{{println .Name}}{{end}}{{end}}'
}
retrato staging | sed '/^$/d' | sort -u > "$tmp/s"; retrato producao | sed '/^$/d' | sort -u > "$tmp/p"
paste -d '|' "$tmp/s" "$tmp/p" | sed 's/|/   |   /'
for v in edge-limiar limiar-ci_internal limiar-ci_pgdata limiar-api limiar-api:ci; do grep -qx "$v" "$tmp/s" || falha "staging sem $v"; done
for v in edge-limiar-prod limiar-prod-ci_internal limiar-prod-ci_pgdata limiar-prod-api limiar-prod-api:ci; do grep -qx "$v" "$tmp/p" || falha "produção sem $v"; done
[[ -z $(comm -12 "$tmp/s" "$tmp/p") ]] || falha "os dois ambientes têm em comum: $(comm -12 "$tmp/s" "$tmp/p")"
[[ $(staging exec -T api printenv ASPNETCORE_ENVIRONMENT) == Staging && $(producao exec -T api printenv ASPNETCORE_ENVIRONMENT) == Production ]] || falha "ambiente trocado"
(cd "$tmp/limiar-prod/infra" && ./postgres/verify-roles.sh >/dev/null) || falha "papéis do banco da produção"

echo "== as duas rotas no mesmo Traefik"
mkdir -p "$tmp/dynamic" "$tmp/acme"
cp traefik/edge-common.yaml "$tmp/dynamic/"
"$tmp/limiar/infra/traefik/gerar-rota.sh" > "$tmp/dynamic/limiar.yaml"
"$tmp/limiar-prod/infra/traefik/gerar-rota.sh" > "$tmp/dynamic/limiar-prod.yaml"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj /CN=pebble -addext subjectAltName=DNS:pebble,IP:127.0.0.1 \
  -keyout "$tmp/acme/key.pem" -out "$tmp/acme/cert.pem" 2>/dev/null
cat > "$tmp/acme/config.json" <<'J'
{"pebble": {"listenAddress": "0.0.0.0:14000", "managementListenAddress": "0.0.0.0:15000",
  "certificate": "/pebble/cert.pem", "privateKey": "/pebble/key.pem", "httpPort": 80, "tlsPort": 443}}
J
chmod -R a+rX "$tmp/acme" "$tmp/dynamic"; chmod a+rx "$tmp"
docker run -d --name "$borda-acme" --network edge-limiar --ip 10.89.10.3 --network-alias pebble --memory 64m -v "$tmp/acme:/pebble:ro" \
  -e PEBBLE_VA_NOSLEEP=1 -e PEBBLE_WFE_NONCEREJECT=0 "$PEBBLE" -config /pebble/config.json >/dev/null
# Como o proxy do Coolify: um só, com o IP fixo em cada rede.
docker create --name "$borda" --network edge-limiar --ip 10.89.10.2 --memory 128m \
  --network-alias staging.limiar.mastsoft.tech --network-alias api.limiar.mastsoft.tech \
  -v "$tmp/dynamic:/dynamic:ro" -v "$tmp/acme/cert.pem:/ca.pem:ro" -e LEGO_CA_CERTIFICATES=/ca.pem "$TRAEFIK" \
  --entrypoints.http.address=:80 --entrypoints.https.address=:443 --providers.file.directory=/dynamic \
  --certificatesresolvers.letsencrypt.acme.httpchallenge.entrypoint=http \
  --certificatesresolvers.letsencrypt.acme.caserver=https://pebble:14000/dir \
  --certificatesresolvers.letsencrypt.acme.storage=/tmp/acme.json >/dev/null
docker network connect --ip 10.89.20.2 edge-limiar-prod "$borda"
docker start "$borda" >/dev/null

export CACERT=$tmp/raiz.pem RESOLVE=10.89.10.2
pelo_dominio() { # domínio → código do /health pela borda, com o certificado conferido
  curl -s --noproxy '*' --max-time 5 -o /dev/null -w '%{http_code}' --cacert "$CACERT" --resolve "$1:443:$RESOLVE" "https://$1/health" || true
}
for _ in $(seq 40); do
  curl -sf --noproxy '*' --max-time 5 --cacert "$tmp/acme/cert.pem" --resolve pebble:15000:10.89.10.3 https://pebble:15000/roots/0 -o "$CACERT" &&
    [[ $(pelo_dominio staging.limiar.mastsoft.tech) == 200 && $(pelo_dominio api.limiar.mastsoft.tech) == 200 ]] && break
  sleep 1
done
smoke() { "$tmp/$1/infra/smoke.sh"; }   # o domínio sai do .env de cada um
smoke limiar
smoke limiar-prod

echo "== derrubar um não toca o outro"
marca() { docker inspect $("$1" ps -q api postgres) --format '{{.Id}} {{.State.StartedAt}}' | sort; }
antes=$(marca staging)
producao down 2>/dev/null
[[ $(pelo_dominio api.limiar.mastsoft.tech) != 200 ]] || falha "produção derrubada, e o domínio dela ainda responde: outra api atendeu"
smoke limiar >/dev/null || falha "o staging caiu junto com a produção"
[[ $(marca staging) == "$antes" ]] || falha "os contêineres do staging mudaram"
docker volume inspect limiar-prod-ci_pgdata limiar-ci_pgdata >/dev/null || falha "sumiu um volume"
producao up -d --wait --wait-timeout 90 api
antes=$(marca producao)
staging down 2>/dev/null
[[ $(pelo_dominio staging.limiar.mastsoft.tech) != 200 ]] || falha "staging derrubado, e o domínio dele ainda responde: outra api atendeu"
for _ in $(seq 10); do [[ $(pelo_dominio api.limiar.mastsoft.tech) != 200 ]] || break; sleep 1; done
smoke limiar-prod >/dev/null || falha "a produção caiu junto com o staging"
[[ $(marca producao) == "$antes" ]] || falha "os contêineres da produção mudaram"
docker volume inspect limiar-prod-ci_pgdata limiar-ci_pgdata >/dev/null || falha "sumiu um volume"
echo "ok, nos dois sentidos"

echo "== a limpeza de imagens de um projeto não toca a do outro"
# Uma imagem sem etiqueta por projeto, como a que cada build deixa para trás, e o mesmo comando do deploy.sh (o test-deploy.sh confere o texto).
velha() { printf 'FROM %s\nLABEL velha=%s\n' "limiar-api:ci" "$1" | docker build -q --label "com.docker.compose.project=$1" -; }
velha_s=$(velha limiar-ci); velha_p=$(velha limiar-prod-ci)
docker image inspect "$velha_s" "$velha_p" >/dev/null || falha "as imagens do teste não existem"
docker image prune -f --filter label=com.docker.compose.project=limiar-ci >/dev/null
! docker image inspect "$velha_s" >/dev/null 2>&1 || falha "a limpeza não apagou a imagem velha do próprio projeto"
docker image inspect "$velha_p" limiar-prod-api:ci limiar-prod-migrate:ci >/dev/null || falha "a limpeza do staging apagou imagem da produção"
docker image rm "$velha_p" >/dev/null
echo "ok"
echo; echo "Staging e produção juntos: tudo ok."
