#!/usr/bin/env bash
# Monta as imagens como a VPS (infra/docker-compose.yml), sobe o PostgreSQL, migra, sobe a api e exige /health 200 (P-780).
# Roda no job `imagens` do ci-backend, ou numa máquina de desenvolvimento com Docker: bash infra/ci-imagens.sh
# Tudo é descartável: senhas geradas na hora, projeto `limiar-ci`, e rede, volume e contêineres apagados no fim.
# Nunca na VPS: recusa se a rede edge-limiar já existe.
set -euo pipefail
cd "$(dirname "$0")"

if docker network inspect edge-limiar >/dev/null 2>&1; then
  echo "a rede edge-limiar já existe: há um Limiar ou uma borda nesta máquina, e este teste não mexe neles" >&2
  exit 2
fi

envfile=$(mktemp)
rede=0
compose=(docker compose --project-name limiar-ci --env-file "$envfile")

fim() {
  local rc=$?
  trap - EXIT
  if (( rc != 0 )); then
    echo "::group::contêineres e logs (falhou com $rc)"
    "${compose[@]}" ps -a || true
    "${compose[@]}" logs --no-color --tail 300 || true
    echo "::endgroup::"
  fi
  # Os dois perfis: só `--profile migrate` desligaria o `db` do env, e o compose recusaria o projeto.
  "${compose[@]}" --profile db --profile migrate down -v --remove-orphans >/dev/null || echo "AVISO: a limpeza falhou" >&2
  if (( rede )); then docker network rm edge-limiar >/dev/null || echo "AVISO: a rede edge-limiar ficou" >&2; fi
  rm -f "$envfile"
  exit "$rc"
}
trap fim EXIT

# Só o download se repete (o Docker Hub e o MCR já devolveram 502). Montar, migrar e conferir valem na primeira.
baixar() {
  local i
  for i in 1 2 3; do
    "$@" && return 0
    (( i == 3 )) || { echo "download falhou (tentativa $i de 3)"; sleep $(( i * 15 )); }
  done
  return 1
}

# Valores só desta execução. Ambiente Staging e perfil de produção do banco: os mesmos da VPS de staging.
cat > "$envfile" <<EOF
COMPOSE_PROFILES=db
LIMIAR_API_IMAGE=limiar-api:ci
LIMIAR_MIGRATE_IMAGE=limiar-migrate:ci
JWT_KEY=$(openssl rand -hex 32)
PLAYER_DIRECTORY_SECRET=$(openssl rand -hex 32)
DEVICE_PEPPER=$(openssl rand -hex 32)
POSTGRES_PASSWORD=$(openssl rand -hex 24)
LIMIAR_OWNER_PASSWORD=$(openssl rand -hex 24)
LIMIAR_APP_PASSWORD=$(openssl rand -hex 24)
EOF

# As imagens base presas por digest, tiradas dos próprios Dockerfiles, e a do postgres do compose.
bases=$(sed -n 's/^FROM \([^ ]*@sha256:[^ ]*\).*/\1/p' ../backend/Dockerfile postgres/migrate/Dockerfile | sort -u)
for imagem in $bases; do baixar docker pull --quiet "$imagem"; done
baixar "${compose[@]}" pull --quiet postgres

echo "== imagens"
"${compose[@]}" build api migrate

# A borda cria esta rede na VPS (infra/proxy/docker-compose.yml).
docker network create --subnet 10.89.10.0/24 edge-limiar >/dev/null
rede=1

echo "== postgres"
"${compose[@]}" up -d --wait --wait-timeout 90 postgres
echo "== migração"
"${compose[@]}" run --rm -T migrate </dev/null
echo "== api"
"${compose[@]}" up -d --wait --wait-timeout 90 api

# De fora do contêiner, pelo IP fixo da api na edge-limiar, como a borda chega nela.
codigo=$(curl --silent --show-error --noproxy '*' --max-time 10 --output /dev/null --write-out '%{http_code}' \
  http://10.89.10.10:8080/health)
echo "/health respondeu $codigo"
[[ $codigo == 200 ]]
