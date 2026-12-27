#!/usr/bin/env bash
# Trava do botão Run workflow do deploy-staging (SEC-R282-05): só passa um commit da staging que o ci-backend já testou.
# Uso: conferir-ci.sh <commit>, num clone com o histórico inteiro, com GH_TOKEN (actions: read), GITHUB_REPOSITORY e
# DEPLOY_STAGING (a variável do repositório: a pausa vale para o botão também).
#
# O ci-backend só roda no push quando um caminho dele muda, então o topo da staging pode não ter execução própria. Por isso a
# pergunta não é "este commit ficou verde?", e sim "os arquivos que o ci-backend olha estão, neste commit, iguais aos do
# último commit que ele aprovou?". Vale mesmo com execução ainda não criada, rodando, vermelha, cancelada ou pulada com
# `[skip ci]`: nesses casos os arquivos diferem e o botão recusa. A lista vem do próprio ci-backend.yml do commit.
# O log é PÚBLICO: só saem hashes.
set -euo pipefail

recusar() { echo "::error::$1"; exit 1; }
sha=${1:-}
[[ $sha =~ ^[0-9a-f]{40}$ ]] || recusar "uso: conferir-ci.sh <commit de 40 letras>"
[[ ${DEPLOY_STAGING:-} == ligado ]] || recusar "o deploy está pausado (variável DEPLOY_STAGING). Ponha 'ligado' para usar o botão"

lista=$(git show "$sha:.github/workflows/ci-backend.yml" | sed -n 's/^ *paths: \(\[.*\]\) *$/\1/p' | head -1 | jq -r '.[]') || lista=""
[[ -n $lista ]] || recusar "não li a lista de caminhos do ci-backend.yml"
# O próprio ci-backend.yml conta sempre: sem isso, encolher a lista liberaria arquivo não testado (SEC-R295-02).
caminhos=(':(glob).github/workflows/ci-backend.yml')
while IFS= read -r c; do caminhos+=(":(glob)$c"); done <<<"$lista"

testado=$(gh api "repos/$GITHUB_REPOSITORY/actions/workflows/ci-backend.yml/runs?branch=staging&event=push&status=success&per_page=1" |
  jq -r '.workflow_runs[0].head_sha // ""') || recusar "não consegui perguntar ao GitHub pelo ci-backend"
[[ $testado =~ ^[0-9a-f]{40}$ ]] || recusar "não há execução verde do ci-backend na staging"
echo "último ci-backend verde: $testado; pedido: $sha"
rc=0
git diff --quiet "$testado" "$sha" -- "${caminhos[@]}" || rc=$?
case $rc in
  0) echo "o que o ci-backend olha é igual nos dois: pode subir" ;;
  1) recusar "o commit muda arquivos que o ci-backend ainda não aprovou. Espere ele terminar verde (ou rode de novo o que falhou)" ;;
  *) recusar "não consegui comparar os dois commits (git diff saiu $rc)" ;;
esac
