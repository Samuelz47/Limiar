#!/usr/bin/env bash
# Deploy do STAGING (03 §7.1). Só à mão, num terminal, como root: sem terminal, recusa (MV-3, M4-T47; o GitHub não chega aqui).
#   ./deploy.sh <commit de 40 letras da staging>
#
# Confere o ci-backend pela consulta pública do GitHub (sem token), mostra o que muda e pede o começo do commit.
# Ordem: backup, código, imagens, drain, monitor, api parada, migração, api nova, conferência. Falhou antes de parar a api: a antiga
# segue no ar. Falhou depois: volta a imagem anterior (o banco fica como está; as migrações só acrescentam).
# Nunca libera a trava de restauração (03 §3.8.6) nem mexe no .env, na borda ou no site. Só roda com `Staging` ESCRITO no .env: vazio,
# produção ou o clone da produção são recusados (SEC-R308-03). Projeto e imagem saem do .env, então a limpeza não alcança outro Limiar.
# Só recebe um commit, e só aceita o que já está na staging do GitHub.
# O que é igual na produção (CI, confirmação, troca e volta) está no deploy-comum.sh.
# No terminal saem só as linhas do `diz`. Todo o resto (backup, migração, monitor, smoke) fica em /var/log/limiar-deploy.log, que
# só o root lê.
# Saída: 0 = no ar (ou já estava); 1 = falhou, a mensagem diz o que ficou no ar; 2 = pedido recusado, nada mudou.
set -uo pipefail

main() {
  # Passa apenas um hash.
  local fase=inicio sha=${1:-}
  if [[ ${1:-} == --continuar ]]; then fase=continuar; sha=${2:-}; fi
  [[ $sha =~ ^[0-9a-f]{40}$ ]] || { echo "RECUSADO: o pedido tem de ser só um commit (40 letras)" >&2; exit 2; }
  # Sem alguém no teclado e vendo a tela, não há confirmação. Na 2ª fase a saída já vai para o log; o teclado é conferido abaixo.
  [[ $fase == continuar || ( -t 0 && -t 1 ) ]] || { echo "RECUSADO: só num terminal, com alguém digitando" >&2; exit 2; }
  [[ $fase == inicio ]] || { true >&3; } 2>/dev/null || exec 3>&1
  cd "$(dirname "$(readlink -f "$0")")" || exit 2
  . ./deploy-comum.sh || exit 2
  rotulo=deploy; fora_do_ar="O STAGING"
  [[ $fase == inicio ]] || ate_o_fim
  # Do .env ou o padrão, nunca do terminal: com as pastas da produção nele, o registro do staging iria para lá (SEC-R324-05).
  estado=$(env_get DEPLOY_STATE_DIR); estado=${estado:-/var/lib/limiar-deploy}
  registro=$(env_get DEPLOY_LOG); registro=${registro:-/var/log/limiar-deploy.log}
  # Antes de tocar em qualquer pasta: na produção, as de estado e de log padrão são as do staging.
  . ./conferir-ambiente.sh || exit 2
  local motivo; motivo=$(nao_e_staging)
  if [[ -n $motivo && $fase == inicio ]]; then echo "RECUSADO: $motivo" >&2; exit 2; fi
  # Aqui só se chega com o script antigo tendo aceitado o .env: o código já é o novo, os containers ainda não.
  [[ -z $motivo ]] || falhar "$motivo; a api antiga segue no ar"
  # O terminal pode ter fechado durante o backup, ou alguém chamou o --continuar sem terminal: os containers não foram tocados.
  [[ $fase == inicio || -t 0 ]] || falhar "sem terminal antes da troca; a api antiga segue no ar. Rode de novo o mesmo comando, num terminal"
  # Na 2ª fase vale a conferência do commit novo, e a recusa precisa chegar ao terminal.
  if [[ $fase == continuar ]]; then
    ( conferir_ambiente ) || falhar "a conferência do ambiente recusou o commit novo; a api antiga segue no ar"
  fi
  conferir_ambiente                    # descarta do terminal o que o compose e os scripts leem
  # Só o root lê a pasta: ela guarda log da api, com dado de mesa (SEC-R282-04). Fora do `if`: no 1º deploy depois desta mudança, a
  # fase de início ainda é a do script antigo. Sem `umask 077` no script inteiro: o `git merge` criaria arquivos que os
  # containers não leem.
  install -d -m 700 "$estado" || exit 2
  find "$estado" -maxdepth 1 -type f -name 'api-*.log' -mmin +43200 -delete   # cópia de log com mais de 30 dias

  if [[ $fase == inicio ]]; then
    # A conexão pode cair no meio, com a api parada: o deploy segue até o fim, e o log fica na VPS.
    trap '' HUP PIPE
    ( umask 077; : >> "$registro" ) || exit 2
    exec 3>&1 >> "$registro" 2>&1
    exec 8>"$estado/.trava"
    flock -n 8 || recusar "outro deploy está em andamento"
    preparar "$sha"
    shopt -s execfail                         # sem isto, um `exec` que falha sai sem religar o Ctrl+C (SEC-R327-03)
    exec ./deploy.sh --continuar "$sha"       # daqui em diante vale o script do commit novo; a trava (fd 8) segue
    falhar "o script do commit novo não rodou; a api antiga segue no ar"
  fi
  trocar "$sha"
}

nao_e_staging() { # escreve o motivo da recusa; nada = é staging
  local ambiente; ambiente=$(ambiente_do_env)
  if pasta_de_producao; then echo "este deploy é só do staging, e esta é a pasta da produção"
  elif [[ ! -f .env ]]; then echo "falta infra/.env"
  elif [[ -z $ambiente ]]; then echo "falta a linha ASPNETCORE_ENVIRONMENT=Staging no infra/.env"
  elif [[ $ambiente != Staging ]]; then echo "este deploy é só do staging (ASPNETCORE_ENVIRONMENT não é Staging)"
  fi
}

preparar() {
  local sha=$1
  diz "pedido: $sha"
  # Nomes por extenso (SEC-R282-02): o git prefere uma tag com o mesmo nome de `staging` ou de `origin/staging`.
  git fetch -q --no-tags origin +refs/heads/staging:refs/remotes/origin/staging || falhar "git fetch; a api não foi tocada"
  git merge-base --is-ancestor "$sha" refs/remotes/origin/staging 2>/dev/null || recusar "o commit não está na staging"
  if [[ $(cat "$estado/no-ar" 2>/dev/null) == "$sha" ]]; then diz "este commit já está no ar"; exit 0; fi
  git merge-base --is-ancestor HEAD "$sha" || { diz "a VPS já tem um commit mais novo que esse: nada a fazer"; exit 0; }
  [[ -z $(git status --porcelain --untracked-files=no) ]] || recusar "há arquivo do repositório alterado à mão na VPS"
  conferir_ci "$sha" staging 1
  confirmar "$sha"
  backup_e_codigo "$sha"
}

main "$@"; exit
