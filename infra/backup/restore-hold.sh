# Leitura da trava de restauração (P-572, 03 §5.3) para os scripts que rodam pelo cron: pg_dump.sh e export-deletions.sh. Não roda
# sozinho: é incluído com `.` e usa o vetor `compose` de quem inclui. O prazo de 1 hora fica na função do banco, não aqui.
#
# restore_hold escreve UM estado, e só `aberta` e `vazio` não são trava fechada:
#   aberta | vazio (nenhuma conta; a trava não se aplica) | old | future | missing (motivos do banco)
#   sem-trava (banco sem a migração da trava: não há como saber se voltou no tempo) | ilegivel (a consulta falhou)
restore_hold() {
  local there state
  # A função pode não existir, e uma consulta só que a citasse falharia igual a banco fora do ar. Por isso são duas.
  there=$(restore_hold_sql "SELECT to_regprocedure('public.limiar_restore_hold()') IS NOT NULL") || { echo ilegivel; return; }
  case $there in t) ;; f) echo sem-trava; return ;; *) echo ilegivel; return ;; esac
  state=$(restore_hold_sql "SELECT CASE WHEN EXISTS (SELECT 1 FROM users) THEN COALESCE(limiar_restore_hold(), 'aberta') ELSE 'vazio' END") ||
    { echo ilegivel; return; }
  echo "${state:-ilegivel}"
}
restore_hold_sql() { "${compose[@]}" exec -T postgres psql -X -q -t -A -v ON_ERROR_STOP=1 -U postgres -d limiar -c "$1" </dev/null; }

# restore_hold_why <estado>: o que houve e o que fazer, para o log.
restore_hold_why() {
  case $1 in
    sem-trava) echo "o banco não tem a trava de restauração, então não há como saber se ele voltou no tempo. Aplique a migração (./conferir-ambiente.sh docker compose run --rm --build migrate) e rode de novo. Se ele acabou de ser restaurado, siga antes o infra/README.md, \"Restaurar\"" ;;
    ilegivel) echo "não deu para ler a trava de restauração (o postgres está no ar? ./conferir-ambiente.sh docker compose ps postgres)" ;;
    *) echo "trava de restauração fechada ($1): a api está parada há mais de 1 h ou o banco voltou no tempo. Libere (infra/README.md, \"A api não abre\") e rode de novo" ;;
  esac
}
