#!/usr/bin/env bash
# Publica o site do Limiar por versão e volta à anterior (M4-T41). Roda na VPS.
#
#   ./publicar.sh                    # monta uma versão nova com os valores de ~/limiar-site.env e põe no ar
#   ./publicar.sh voltar [versão]    # volta à anterior (ou à versão dada), sem reiniciar nada
#   ./publicar.sh listar             # versões guardadas e qual está no ar
#
# Cada versão é uma pasta em /srv/limiar-site (SITE_DIR); o link `atual` diz qual está no ar e o `anterior`, para onde voltar.
# Os valores do vendedor ficam só na VPS (SITE_VALORES): nunca no repositório, na linha de comando nem na saída deste script.
set -euo pipefail
cd "$(dirname "$0")"

export SITE_DIR=${SITE_DIR:-/srv/limiar-site}
valores=${SITE_VALORES:-$HOME/limiar-site.env}
erro() { echo "ERRO: $*" >&2; exit 1; }

no_link() { readlink "$SITE_DIR/$1" 2>/dev/null || true; }

apontar() { # link, versão — troca atômica: quem acessa vê a versão velha ou a nova, nunca nenhuma
  ln -sfn "$2" "$SITE_DIR/.$1.novo"
  python3 -c 'import os, sys; os.replace(sys.argv[1], sys.argv[2])' "$SITE_DIR/.$1.novo" "$SITE_DIR/$1"
  # Em Docker Desktop (macOS/VirtioFS), ler o diretório atualiza o cache do link simbólico no container.
  docker compose exec -T site ls /srv/site > /dev/null 2>&1 || true
}

permissao() {
  python3 -c 'import os, sys; print(oct(os.stat(sys.argv[1]).st_mode & 0o777)[2:])' "$1"
}

# O container está servindo mesmo os arquivos desta versão? (Termos: a página que leva os dados preenchidos.)
servindo() {
  local pagina
  # Obrigatórios nunca podem faltar (SEC-S1-138).
  for pagina in index.html termos/index.html app-ads.txt; do
    [[ -f "$SITE_DIR/$1/$pagina" ]] || return 1
    docker compose exec -T site wget -q -O - "http://127.0.0.1:8080/${pagina%index.html}" 2>/dev/null \
      | cmp -s - "$SITE_DIR/$1/$pagina" || return 1
  done
  # Opcionais: conferidos só quando publicados nesta versão.
  for pagina in .well-known/assetlinks.json .well-known/apple-app-site-association; do
    [[ -f "$SITE_DIR/$1/$pagina" ]] || continue
    docker compose exec -T site wget -q -O - "http://127.0.0.1:8080/$pagina" 2>/dev/null \
      | cmp -s - "$SITE_DIR/$1/$pagina" || return 1
  done
}

por_no_ar() { # versão
  local nova=$1 antes
  antes=$(no_link atual)
  [[ $nova != "$antes" ]] || erro "$nova já está no ar"
  apontar atual "$nova"
  if ! docker compose up -d --wait --wait-timeout 60 || ! servindo "$nova"; then
    if [[ -n $antes ]]; then
      apontar atual "$antes"
      erro "o serviço não respondeu com $nova; continua no ar a $antes. Veja: docker compose -f $PWD/docker-compose.yml logs"
    fi
    rm -f "$SITE_DIR/atual"
    erro "o serviço não respondeu com $nova; nada foi ao ar. Veja: docker compose -f $PWD/docker-compose.yml logs"
  fi
  [[ -z $antes ]] || apontar anterior "$antes"
  echo "No ar: $nova${antes:+ (para voltar à $antes: ./publicar.sh voltar)}"
}

case ${1:-publicar} in
  publicar)
    [[ -f $valores ]] || erro "falta $valores (infra/README.md, \"Site\")"
    [[ $(permissao "$valores") == [46]00 ]] || erro "$valores pode ser lido por outros: chmod 600 $valores"
    versao=$(date -u +%Y%m%dT%H%M%SZ)-$(git rev-parse --short HEAD)
    mkdir -p "$SITE_DIR" && chmod 755 "$SITE_DIR"   # o container lê como nobody
    python3 ../../site/preencher.py --valores "$valores" --saida "$SITE_DIR/$versao"
    por_no_ar "$versao"
    ;;
  voltar)
    versao=${2:-$(no_link anterior)}
    [[ -n $versao ]] || erro "não há versão anterior (./publicar.sh listar)"
    [[ $versao =~ ^[0-9A-Za-z][0-9A-Za-z._-]*$ && -f $SITE_DIR/$versao/index.html && ! -L $SITE_DIR/$versao ]] \
      || erro "não existe a versão '$versao' em $SITE_DIR (./publicar.sh listar)"
    por_no_ar "$versao"
    ;;
  listar)
    atual=$(no_link atual); anterior=$(no_link anterior)
    for pasta in "$SITE_DIR"/*/; do
      v=$(basename "$pasta")
      [[ -d $pasta && ! -L $SITE_DIR/$v ]] || continue
      case $v in "$atual") echo "$v  <- no ar" ;; "$anterior") echo "$v  <- anterior" ;; *) echo "$v" ;; esac
    done
    ;;
  *) echo "uso: $0 [publicar | voltar [versão] | listar]" >&2; exit 2 ;;
esac
