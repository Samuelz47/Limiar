#!/usr/bin/env bash
# Versão na PRODUÇÃO, com a aprovação do PO (M4-T46; 03 §7.1, "Como uma versão chega à produção"). Só à mão, num terminal, como root:
#   ./deploy-producao.sh <commit de 40 letras da main>
#   ./deploy-producao.sh --urgente "<motivo>" <commit de 40 letras da main>
#
# Recusa sem terminal, fora do ambiente Production, commit fora da main, mais velho que o que está no ar, com o ci-backend sem
# aprovar aqueles arquivos, com arquivo alterado à mão, ou que não passou pelo staging. "Passou" são duas conferências: o conteúdo
# é o de um commit da linha principal da staging, e o deploy.sh registrou lá um commit com os mesmos arquivos que o ci-backend
# olha. O --urgente dispensa só essas duas, e o CI passa a ser o da main.
# Depois: mostra o que muda, pede o começo do commit, e segue a ordem do staging (backup, código, imagens, drain, monitor, api
# parada, migração, api nova, conferência, volta). Se o monitor alertar, pede outra confirmação. Avisa no Telegram a cada versão.
# O terminal, a confirmação e o registro barram ENGANO, não ataque: quem tem root abre um terminal e escreve no registro.
# Saída: 0 = no ar (ou já estava); 1 = falhou, a mensagem diz o que ficou no ar; 2 = pedido recusado, nada mudou.
set -uo pipefail

uso() { echo "uso: $0 [--urgente \"<motivo>\"] <commit de 40 letras da main>" >&2; exit 2; }
nao() { echo "RECUSADO: $1" >&2; exit 2; }

main() {
  local fase=inicio urgente=0 motivo="" sha=""
  case ${1:-} in
    --continuar) fase=continuar; (( $# == 2 )) || uso; sha=$2 ;;
    --urgente) (( $# == 3 )) || uso; urgente=1; motivo=$2; sha=$3 ;;
    *) (( $# == 1 )) || uso; sha=$1 ;;
  esac
  [[ $sha =~ ^[0-9a-f]{40}$ ]] || uso
  [[ $fase == inicio ]] || { true >&3; } 2>/dev/null || exec 3>&1
  cd "$(dirname "$(readlink -f "$0")")" || exit 2
  . ./deploy-comum.sh || exit 2
  local aprovado="" pasta=""
  if [[ $fase == continuar ]]; then
    # A aprovação é lida e apagada antes de qualquer recusa: uma que sobrasse serviria depois, sem confirmação (SEC-R324-02).
    pasta=$(env_get DEPLOY_STATE_DIR)
    if [[ -n $pasta ]]; then aprovado=$(cat "$pasta/.aprovado" 2>/dev/null); rm -f "$pasta/.aprovado"; fi
    ate_o_fim
  fi
  # Sem alguém no teclado e vendo a tela, não há aprovação. Na 2ª fase a saída já vai para o log.
  [[ -t 0 && ( $fase == continuar || -t 1 ) ]] || nao "só num terminal, com alguém digitando"
  if (( urgente )); then
    [[ $motivo =~ [^[:space:]] ]] || nao "o --urgente pede o motivo"
    [[ $motivo != *$'\n'* && $motivo != *$'\t'* && $(printf '%s' "$motivo" | visiveis) == "$motivo" ]] ||
      nao "o motivo não pode ter quebra de linha nem caractere de controle"
  fi
  . ./conferir-ambiente.sh || exit 2
  [[ $(ambiente_do_env) == Production ]] || nao "este é o deploy da produção, e o infra/.env não diz ASPNETCORE_ENVIRONMENT=Production"
  # Confere cada linha do .env e descarta do terminal tudo o que o compose e os scripts leem. Na 2ª fase vale o compose do commit
  # novo, e a recusa precisa chegar ao terminal.
  if [[ $fase == continuar ]]; then
    rotulo=deploy-producao; registro=$(env_get DEPLOY_LOG)
    ( conferir_ambiente ) || falhar "a conferência do ambiente recusou o commit novo; a api antiga segue no ar"
  fi
  conferir_ambiente

  rotulo=deploy-producao; fora_do_ar="A PRODUÇÃO"
  estado=$(env_get DEPLOY_STATE_DIR); registro=$(env_get DEPLOY_LOG) # a conferência já exigiu os dois
  install -d -m 700 "$estado" || exit 2
  find "$estado" -maxdepth 1 -type f -name 'api-*.log' -mmin +43200 -delete

  if [[ $fase == inicio ]]; then
    trap '' HUP PIPE
    ( umask 077; : >> "$registro" ) || exit 2
    exec 3>&1 >> "$registro" 2>&1
    exec 8>"$estado/.trava"
    flock -n 8 || recusar "outro deploy está em andamento"
    rm -f "$estado/.aprovado"
    preparar "$sha" "$urgente" "$motivo"
    shopt -s execfail                              # sem isto, um `exec` que falha sai sem religar o Ctrl+C (SEC-R327-03)
    exec ./deploy-producao.sh --continuar "$sha"   # daqui em diante vale o script do commit novo; a trava (fd 8) segue
    rm -f "$estado/.aprovado"
    falhar "o script do commit novo não rodou; a api antiga segue no ar"
  fi

  # A 2ª fase só segue a aprovação que a 1ª acabou de gravar, no mesmo processo (o `exec` mantém o número): chamada à mão,
  # o número é outro, e nenhuma conferência é pulada.
  [[ $aprovado == "$$ $sha "[01] && $(git rev-parse HEAD) == "$sha" ]] || recusar "--continuar é do próprio script; chame sem ele"
  URGENTE=${aprovado##* }
  trocar "$sha"
}

preparar() {
  local sha=$1 urgente=$2 motivo=$3 noar
  diz "pedido: $sha"
  (( urgente == 0 )) || diz "URGENTE. Motivo: $motivo"
  # Nomes por extenso (D-250): sem tags, e uma tag chamada `main` ou `origin/main` não vale pela branch.
  git fetch -q --no-tags origin +refs/heads/main:refs/remotes/origin/main +refs/heads/staging:refs/remotes/origin/staging ||
    falhar "git fetch; a api não foi tocada"
  git merge-base --is-ancestor "$sha" refs/remotes/origin/main 2>/dev/null || recusar "o commit não está na main"
  noar=$(cat "$estado/no-ar" 2>/dev/null)
  if [[ $noar == "$sha" ]]; then diz "este commit já está no ar"; exit 0; fi
  if [[ -n $noar ]]; then
    git merge-base --is-ancestor "$noar" "$sha" 2>/dev/null || recusar "o commit é mais velho que o que está no ar ($noar)"
  fi
  git merge-base --is-ancestor HEAD "$sha" || recusar "o commit é mais velho que o código que está na pasta da produção"
  [[ -z $(git status --porcelain --untracked-files=no) ]] || recusar "há arquivo do repositório alterado à mão na VPS"

  if (( urgente )); then
    conferir_ci "$sha" main 100
    confirmar "$sha" "URGENTE, sem passar pelo staging. Motivo: $motivo"$'\n'"Compare o commit com o da tela do GitHub. "
  else
    veio_da_staging "$sha"
    rodou_no_staging "$sha"
    conferir_ci "$sha" staging 100
    confirmar "$sha" "Compare o commit com o da tela do GitHub. "
  fi
  backup_e_codigo "$sha"
  echo "$$ $sha $urgente" > "$estado/.aprovado" || falhar "não gravei a aprovação; a api não foi tocada"
}

# O conteúdo inteiro (a tree) é o de um commit da linha principal da staging. Conteúdo, e não commit: o do PR para a main é novo.
veio_da_staging() {
  local tree trees
  tree=$(git rev-parse "$1^{tree}") && trees=$(git log --first-parent --format=%T refs/remotes/origin/staging) ||
    recusar "não consegui ler a staging; nada mudou"
  grep -qx "$tree" <<<"$trees" || recusar "o conteúdo do commit não é o de nenhum commit da staging (correção direta na main? devolva à staging, ou use --urgente)"
}

# Um commit com os mesmos arquivos que o ci-backend olha ficou no ar no staging. O registro é do staging e é lido só como DADO:
# arquivo comum, cada linha um commit de 40 letras. Nada dele é executado nem incluído, e o git é o do clone da produção.
rodou_no_staging() {
  local sha=$1 pasta f linha
  pasta=$(_ca_limpo ../../limiar/infra/.env DEPLOY_STATE_DIR)
  f=${pasta:-/var/lib/limiar-deploy}/no-ar-historico
  [[ -e $f || -L $f ]] || recusar "não há registro do que rodou no staging"
  [[ -f $f && ! -L $f ]] || recusar "o registro do staging não é um arquivo comum"
  ! LC_ALL=C grep -aqvE '^[0-9a-f]{40}$' "$f" || recusar "o registro do staging tem linha que não é um commit"
  caminhos_do_ci "$sha"
  while IFS= read -r linha || [[ -n $linha ]]; do
    git cat-file -e "$linha^{commit}" 2>/dev/null || continue
    ! git diff --quiet "$linha" "$sha" -- "${CAMINHOS[@]}" || { diz "rodou no staging em $linha"; return 0; }
  done < "$f"
  recusar "este conteúdo nunca ficou no ar no staging"
}

alerta_do_monitor() {
  printf '\nO monitor ALERTOU antes da troca. Veja %s e a cópia do log da api em %s.\nPara trocar mesmo assim, digite TROCAR: ' "$registro" "$estado" >&3
  if perguntar && [[ $RESPOSTA == TROCAR ]]; then diz "troca confirmada com o alerta do monitor"; return 0; fi
  "${compose[@]}" restart api
  falhar "o monitor alertou e a troca não foi confirmada; a api antiga foi reiniciada e segue no ar"
}

depois_de_subir() {
  local quanto=não
  [[ $URGENTE != 1 ]] || quanto=SIM
  ./monitor/integrity-watch.sh --avisar "versão no ar: $1 (urgente: $quanto)" </dev/null ||
    diz "ATENÇÃO: a versão está no ar, mas o aviso do Telegram NÃO saiu"
  [[ $URGENTE != 1 ]] || diz "LEMBRE: abra agora o PR da main para a staging (merge commit), senão a próxima versão é recusada"
}

main "$@"; exit
