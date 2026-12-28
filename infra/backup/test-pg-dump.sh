#!/usr/bin/env bash
# Teste do pg_dump.sh (P-118, SEC-M4L2-04) sem Docker, VPS nem provedor: o rclone é o DE VERDADE, com remotos sobre um
# diretório local e um rclone.conf só do teste; um `compose` falso devolve o dump e o índice, e um `curl` falso grava o
# ping. Uso: ./test-pg-dump.sh  (sai 0 se passar). Precisa do rclone (apt-get install rclone): roda no CI.
set -uo pipefail
here=$(cd "$(dirname "$0")" && pwd)
command -v rclone >/dev/null || { echo "FAIL rclone não instalado (apt-get install -y rclone)" >&2; exit 2; }
real_rclone=$(command -v rclone)
t=$(mktemp -d); trap 'rm -rf "$t"' EXIT
fails=0
# Nada do rclone de quem roda o teste entra aqui.
for v in $(compgen -e); do [[ $v == RCLONE_* || $v == BACKUP_* ]] && unset "$v"; done

# Cópia do script numa árvore própria: ele lê o `.env` da pasta de cima, e o de verdade não pode entrar.
mkdir -p "$t/infra/backup" "$t/bin"
cp "$here/pg_dump.sh" "$here/restore-hold.sh" "$t/infra/backup/"
cp "$here/../conferir-ambiente.sh" "$here/../docker-compose.yml" "$t/infra/"

cat > "$t/compose" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$FAKE_COMPOSE_ARGV"
case " $* " in
  *" pg_restore --list "*) cat >/dev/null
    for tb in chip_ledger house_ledger wallets table_escrow wallet_operations; do echo "1; 0 0 TABLE public $tb limiar_owner"; done ;;
  # A trava (P-654). FAKE_HOLD: um estado por leitura, separados por vírgula; o último se repete. "caiu" = a consulta falha.
  *to_regprocedure*) [[ ${FAKE_HOLD:-} != caiu ]] || exit 2; echo "${FAKE_HAS_HOLD:-t}" ;;
  *limiar_restore_hold*) echo x >> "$FAKE_HOLD_READS"; n=$(wc -l < "$FAKE_HOLD_READS")
    IFS=, read -ra states <<<"${FAKE_HOLD-aberta}"; (( n <= ${#states[@]} )) || n=${#states[@]}
    st=""; (( n == 0 )) || st=${states[n - 1]}
    [[ $st != caiu ]] || exit 2
    echo "$st" ;;
  *" pg_dump "*) echo "PGDMP-conteudo-pessoal-do-teste" ;;
esac
FAKE
cat > "$t/bin/curl" <<'FAKE'
#!/usr/bin/env bash
echo "${@: -1}" >> "$FAKE_PINGS"
FAKE
# Grava a linha de comando de cada chamada e passa ao rclone de verdade.
cat > "$t/bin/rclone" <<FAKE
#!/usr/bin/env bash
echo "\$*" >> "\$FAKE_RCLONE_ARGV"
# FAKE_CORROMPE: o que chega ao destino tem o mesmo tamanho do dump e um byte diferente.
if [[ -n "\${FAKE_CORROMPE:-}" && \$1 == copyto && \$3 == *.dump ]]; then
  { printf 'X'; tail -c +2 "\$3"; } > "\$FAKE_CORROMPE"
  exec "$real_rclone" copyto "\$2" "\$FAKE_CORROMPE" "\$4"
fi
exec "$real_rclone" "\$@"
FAKE
chmod +x "$t/compose" "$t/bin/curl" "$t/bin/rclone"

export PATH="$t/bin:$PATH" COMPOSE_CMD="$t/compose" RCLONE_CONFIG="$t/rclone.conf" BACKUP_DIR="$t/local" \
  BACKUP_PING_URL="http://ping.invalid/ok" FAKE_COMPOSE_ARGV="$t/compose.argv" FAKE_RCLONE_ARGV="$t/rclone.argv" FAKE_PINGS="$t/pings" FAKE_HOLD_READS="$t/hold-reads"

pw_plain=senha-secreta-do-teste; salt_plain=sal-secreto-do-teste; s3_secret=chave-secreta-do-provedor
pw=$("$real_rclone" obscure "$pw_plain"); salt=$("$real_rclone" obscure "$salt_plain")
# remote_crypt <nome> <pasta> [linha extra]
remote_crypt() { printf '[%s]\ntype = crypt\nremote = base:%s\npassword = %s\npassword2 = %s\n%s\n\n' "$1" "$2" "$pw" "$salt" "${3:-}"; }
{
  printf '[base]\ntype = local\n\n'
  printf '[bucket]\ntype = s3\nprovider = Other\naccess_key_id = id-do-teste\nsecret_access_key = %s\nendpoint = http://127.0.0.1:9\n\n' "$s3_secret"
  remote_crypt limiar-crypt "$t/dest"
  remote_crypt crypt-nomes-abertos "$t/dest-nomes" "filename_encryption = off"
  remote_crypt crypt-explicito "$t/dest-explicito" "no_data_encryption = false"
  remote_crypt crypt-sem-dados "$t/dest-recusado" "no_data_encryption = true"
  remote_crypt crypt-sem-dados-1 "$t/dest-recusado" "no_data_encryption = 1"
  remote_crypt crypt-sem-dados-T "$t/dest-recusado" "no_data_encryption = True"
  printf '[apelido]\ntype = alias\nremote = base:%s\n\n' "$t/dest-recusado"
  printf '[apelido-do-crypt]\ntype = alias\nremote = limiar-crypt:\n'
} > "$t/rclone.conf"

reset() {
  rm -rf "$t/local" "$t/dest" "$t/dest-nomes" "$t/dest-explicito" "$t/dest-recusado" "$t/pings" "$t/hold-reads" "$t/compose.argv" "$t/rclone.argv" "$t/infra/.env" "$t/out"
}
run() { (cd "$t" && env ${refused_env:+"$refused_env"} "$t/infra/backup/pg_dump.sh" >"$t/out" 2>&1); echo $?; }
check() { # nome esperado obtido
  if [[ $2 == "$3" ]]; then echo "ok   $1"; else echo "FAIL $1: esperado '$2', obtido '$3'"; sed 's/^/     | /' "$t/out" 2>/dev/null; fails=$((fails + 1)); fi
}
count() { if [[ -f $2 ]]; then grep -cE -- "$1" "$2" || true; else echo 0; fi; }
no_secrets() { # nome: senha, sal (claros e ofuscados) e chave do provedor fora do log e das linhas de comando
  local found=0 s
  for s in "$pw_plain" "$salt_plain" "$pw" "$salt" "$s3_secret"; do
    cat "$t/out" "$t/rclone.argv" "$t/compose.argv" "$t/pings" 2>/dev/null | grep -qF -- "$s" && found=$((found + 1))
  done
  check "$1: nenhum segredo no log nem na linha de comando" 0 "$found"
}
# refused <nome> <valor de BACKUP_RCLONE_REMOTE> <trecho da mensagem>
refused() {
  reset
  local rc; rc=$(BACKUP_RCLONE_REMOTE=$2 run)
  check "$1: sai diferente de 0" 1 "$([[ $rc != 0 ]] && echo 1 || echo 0)"
  check "$1: diz o motivo" 1 "$([[ $(count "$3" "$t/out") -ge 1 ]] && echo 1 || echo 0)"
  check "$1: diz como corrigir" 1 "$(count 'crie um remoto do tipo crypt' "$t/out")"
  check "$1: ping de falha" 1 "$(count '^http://ping.invalid/ok/fail$' "$t/pings")"
  check "$1: nem começa o dump" 0 "$(count pg_dump "$t/compose.argv")"
  check "$1: nada é enviado" 0 "$(count '^(copy|copyto|rcat|sync|move|moveto) ' "$t/rclone.argv")"
  check "$1: nada no destino" 0 "$(find "$t"/dest* -type f 2>/dev/null | wc -l)"
  no_secrets "$1"
}

line='não é <remoto>:<pasta>'
refused "remoto inexistente" "nao-existe:dumps" "não deu para ler|remoto inexistente"
refused "remoto local" "base:$t/dest-recusado" "tipo: local"
refused "remoto s3 sem crypt" "bucket:limiar" "tipo: s3"
refused "alias para local" "apelido:dumps" "tipo: alias"
refused "alias para um crypt" "apelido-do-crypt:dumps" "tipo: alias"
refused "crypt sem cifra nos dados (true)" "crypt-sem-dados:dumps" "no_data_encryption ligado"
refused "crypt sem cifra nos dados (1)" "crypt-sem-dados-1:dumps" "no_data_encryption ligado"
refused "crypt sem cifra nos dados (True)" "crypt-sem-dados-T:dumps" "no_data_encryption ligado"
refused "caminho local absoluto" "$t/dest-recusado" "$line"
refused "caminho local relativo" "dest-recusado" "$line"
refused "caminho local com dois-pontos" "./dest-recusado:x" "$line"
refused "crypt montado na linha" ":crypt,remote=$t/dest-recusado,password=$pw:dumps" "$line"
refused "s3 montado na linha" ":s3,secret_access_key=$s3_secret:dumps" "$line"
refused "local montado na linha" ":local:$t/dest-recusado" "$line"
refused "parâmetro na linha sobre um crypt" "limiar-crypt,no_data_encryption=true:dumps" "$line"
# env_refused <nome> <VAR=valor>: pelo `env`, porque o rclone mantém o hífen do nome do remoto e o bash não exporta nome assim.
env_refused() {
  refused_env=$2 refused "$1" "limiar-crypt:dumps" "${2%%=*}"
}
env_refused "variável do backend desliga a cifra" "RCLONE_CRYPT_NO_DATA_ENCRYPTION=true"
env_refused "variável do backend troca a senha" "RCLONE_CRYPT_PASSWORD=$pw"
env_refused "variável do backend troca o destino" "RCLONE_CRYPT_REMOTE=base:$t/dest-recusado"
env_refused "variável do remoto (com hífen) desliga a cifra" "RCLONE_CONFIG_LIMIAR-CRYPT_NO_DATA_ENCRYPTION=true"
env_refused "variável do remoto (com hífen) troca o tipo" "RCLONE_CONFIG_LIMIAR-CRYPT_TYPE=alias"
env_refused "variável do remoto (com sublinhado)" "RCLONE_CONFIG_LIMIAR_CRYPT_NO_DATA_ENCRYPTION=true"
# Remoto que só existe no ambiente: não há o que ler no arquivo.
RCLONE_CONFIG_SOAMBIENTE_TYPE=crypt refused "remoto só em variável de ambiente" "soambiente:dumps" "RCLONE_CONFIG_SOAMBIENTE_TYPE"

# rclone.conf que não dá para ler (cifrado, sem a senha da configuração).
printf '# Encrypted rclone configuration File\n\nRCLONE_ENCRYPT_V0:\nYWJj\n' > "$t/rclone.enc"
RCLONE_CONFIG="$t/rclone.enc" refused "rclone.conf ilegível" "limiar-crypt:dumps" "não deu para ler"

# O destino vindo do .env (como na VPS) passa pela mesma checagem, mesmo com BACKUP_ALLOW_LOCAL_ONLY=1.
reset; printf 'ASPNETCORE_ENVIRONMENT=Staging\nBACKUP_RCLONE_REMOTE=base:%s\nBACKUP_ALLOW_LOCAL_ONLY=1\n' "$t/dest-recusado" > "$t/infra/.env"
check "destino do .env sem cifra é recusado" 1 "$([[ $(run) != 0 ]] && echo 1 || echo 0)"
check "destino do .env: nada enviado" 0 "$(find "$t"/dest* -type f 2>/dev/null | wc -l)"

# Como hoje: sem destino falha; com BACKUP_ALLOW_LOCAL_ONLY=1 fica só a cópia local.
reset; check "sem destino falha" 1 "$([[ $(run) != 0 ]] && echo 1 || echo 0)"
reset; check "só local, para teste, sai 0" 0 "$(BACKUP_ALLOW_LOCAL_ONLY=1 run)"
check "só local: dump no disco" 1 "$(find "$t/local" -name 'limiar-*.dump' | wc -l)"

# Aceito: envia cifrado, e o que volta pelo crypt é o mesmo arquivo.
accepted() { # nome remoto pasta-do-destino
  reset
  check "$1: sai 0" 0 "$(BACKUP_RCLONE_REMOTE=$2:dumps run)"
  check "$1: dois arquivos no destino" 2 "$(find "$3" -type f | wc -l)"
  check "$1: conteúdo não aparece no destino" 0 "$(grep -rlaE 'PGDMP|conteudo-pessoal' "$3" | wc -l)"
  local f ciphered=0
  while IFS= read -r f; do [[ $(head -c 6 "$f") == RCLONE ]] && ciphered=$((ciphered + 1)); done < <(find "$3" -type f)
  check "$1: os dois com o cabeçalho do crypt" 2 "$ciphered"
  mkdir -p "$t/back"; rm -f "$t"/back/*
  "$real_rclone" copy "$2:dumps" "$t/back"
  local dump; dump=$(find "$t/local" -name 'limiar-*.dump')
  check "$1: o rclone decifra o mesmo dump" 0 "$(cmp -s "$dump" "$t/back/$(basename "$dump")"; echo $?)"
  check "$1: sha256 do arquivo restaurado confere" 0 "$(cd "$t/back" && sha256sum -c ./*.sha256 >/dev/null 2>&1; echo $?)"
  check "$1: ping de sucesso, sem falha" "http://ping.invalid/ok" "$(cat "$t/pings")"
  no_secrets "$1"
}
accepted "crypt" limiar-crypt "$t/dest"
check "crypt: nomes também cifrados" 0 "$(find "$t/dest" -name '*limiar-*' | wc -l)"
# Arquivo baixado direto do bucket (sem decifrar): o restore-test recusa com a explicação, antes do Docker.
raw=$(find "$t/dest" -type f | head -1)
"$here/restore-test.sh" "$raw" >"$t/out" 2>&1; check "restore-test recusa arquivo ainda cifrado" 2 $?
check "restore-test diz para baixar pelo crypt" 1 "$(count 'arquivo ainda cifrado' "$t/out")"
accepted "crypt com nomes abertos (dados cifrados)" crypt-nomes-abertos "$t/dest-nomes"
accepted "crypt com no_data_encryption = false" crypt-explicito "$t/dest-explicito"

# Cópia remota diferente e do mesmo tamanho: o crypt não guarda hash, então só a comparação dos bytes pega.
reset
check "cópia remota corrompida: falha" 1 "$([[ $(FAKE_CORROMPE="$t/corrompido" BACKUP_RCLONE_REMOTE=limiar-crypt:dumps run) != 0 ]] && echo 1 || echo 0)"
check "cópia remota corrompida: ping de falha" 1 "$(count '^http://ping.invalid/ok/fail$' "$t/pings")"
check "cópia remota corrompida: não diz conferida" 0 "$(count 'cópia remota conferida' "$t/out")"

# ------------------------------------------------------------------ trava de restauração (P-654)
# Cópias antigas e vencidas nos dois lados: com a trava aberta elas são apagadas, e é isso que dá valor aos casos presos.
with_old() {
  reset; mkdir -p "$t/local"
  echo velho | tee "$t/local/limiar-20260101T041700Z.dump" > "$t/local/limiar-20260101T041700Z.dump.sha256"
  touch -d '60 days ago' "$t"/local/limiar-20260101*
  "$real_rclone" copy "$t/local" limiar-crypt:dumps
}
backup() { BACKUP_RCLONE_REMOTE=limiar-crypt:dumps run; }
olds() { echo "$(find "$t/local" -name 'limiar-20260101*' | wc -l) $("$real_rclone" lsf limiar-crypt:dumps | grep -c '^limiar-20260101')"; }
news() { echo "$(find "$t/local" -name 'limiar-*' ! -name 'limiar-20260101*' | wc -l) $("$real_rclone" lsf limiar-crypt:dumps | grep -vc '^limiar-20260101')"; }
# held <nome> <estados> <motivo no log> <novos: local e remoto> <chamadas ao pg_dump>
held() {
  with_old
  check "$1: falha" 1 "$(FAKE_HOLD=$2 backup)"
  check "$1: diz o motivo e o que fazer" 1 "$([[ $(count "$3" "$t/out") -ge 1 ]] && echo 1 || echo 0)"
  check "$1: só o ping de falha" "http://ping.invalid/ok/fail" "$(cat "$t/pings")"
  check "$1: cópias antigas intactas, local e remota" "2 2" "$(olds)"
  check "$1: arquivos novos" "$4" "$(news)"
  check "$1: chamadas ao pg_dump" "$5" "$(count ' pg_dump ' "$t/compose.argv")"
}
with_old; check "trava aberta: sai 0" 0 "$(backup)"
check "trava aberta: as vencidas saem dos dois lados" "0 0" "$(olds)"
check "trava aberta: dump e sha256 nos dois lados" "2 2" "$(news)"

for st in old future missing; do held "presa ($st)" $st "fechada \($st\).*A api não abre" "0 0" 0; done
held "trava ilegível" caiu "não deu para ler a trava" "0 0" 0
held "trava sem resposta" "" "não deu para ler a trava" "0 0" 0
held "trava com resposta estranha" "talvez" "fechada \(talvez\)" "0 0" 0
FAKE_HAS_HOLD=f held "banco sem a trava" aberta "run --rm --build migrate" "0 0" 0
# A trava fecha no meio: entre a checagem e o fim do dump, e entre o dump e a limpeza.
held "presa durante o dump" aberta,old "dump descartado: trava" "0 0" 1
held "ilegível depois do dump" aberta,caiu "dump descartado: não deu" "0 0" 1
held "contas sumiram durante o dump" aberta,vazio "dump descartado: as contas sumiram" "0 0" 1
held "presa durante o envio" aberta,aberta,old "a limpeza não rodou: trava" "2 2" 1

# Banco sem nenhuma conta: a trava não se aplica. O dump sai, mas não vale como motivo para apagar as cópias anteriores.
with_old; check "sem contas: sai 0" 0 "$(FAKE_HOLD=vazio backup)"
check "sem contas: dump nos dois lados" "2 2" "$(news)"
check "sem contas: cópias antigas intactas" "2 2" "$(olds)"
with_old; check "a primeira conta chega durante o dump: sai 0" 0 "$(FAKE_HOLD=vazio,aberta backup)"

# Produção nova (P-685): sem contas e sem histórico, sucesso nas duas rodadas, mesmo já havendo o dump vazio de ontem.
reset
check "produção nova: 1ª rodada sai 0" 0 "$(FAKE_HOLD=vazio backup)"
touch -d '1 day ago' "$t"/local/limiar-*
sleep 1
check "produção nova: 2ª rodada sai 0" 0 "$(FAKE_HOLD=vazio backup)"
check "produção nova: dois dumps nos dois lados" "4 4" "$(news)"
check "produção nova: só pings de sucesso" 2 "$(count '^http://ping.invalid/ok$' "$t/pings")"
check "produção nova: nenhum ping de falha" 0 "$(count '/fail$' "$t/pings")"

# Banco esvaziado depois de um backup com contas: falha, sem dump e sem apagar nada.
emptied() { # nome
  : > "$t/pings"; : > "$t/compose.argv"; rm -f "$t/hold-reads"
  local before; before="$(olds) $(news)"
  check "$1: falha" 1 "$(FAKE_HOLD=vazio backup)"
  check "$1: diz o motivo" 1 "$(count 'já houve backup com contas' "$t/out")"
  check "$1: só o ping de falha" "http://ping.invalid/ok/fail" "$(cat "$t/pings")"
  check "$1: nenhum dump" 0 "$(count ' pg_dump ' "$t/compose.argv")"
  check "$1: cópias intactas, local e remota" "$before" "$(olds) $(news)"
}
with_old; check "antes de esvaziar: backup com contas sai 0" 0 "$(backup)"
# As cópias com contas envelhecem além de BACKUP_KEEP_DAYS: a marca não depende delas.
touch -d '60 days ago' "$t"/local/limiar-*
emptied "esvaziado"
emptied "esvaziado, dia seguinte"
rm -f "$t"/local/limiar-*; emptied "esvaziado, sem dump local"
# Quem atualizou antes de a marca existir: a lista de exclusões prova que houve contas.
with_old; mkdir -p "$t/local/exclusoes"; : > "$t/local/exclusoes/exclusoes-20260101T004100Z.csv"
emptied "esvaziado, só com lista de exclusões"

# Outro backup rodando (SEC-R282-03): o cron sai 0 sem dump; com BACKUP_LOCK_WAIT (o deploy), espera e faz o dump, ou sai 1.
busy() { mkdir -p "$t/local"; rm -f "$t/trava-pega"; ( flock 9; : > "$t/trava-pega"; exec sleep "$1" ) 9>"$t/local/.lock" & until [[ -e $t/trava-pega ]]; do sleep .05; done; }
dumps() { find "$t/local" -name 'limiar-*.dump' | wc -l; }
reset; busy 3
check "ocupado, cron: sai 0" 0 "$(BACKUP_RCLONE_REMOTE=limiar-crypt:dumps run)"
check "ocupado, cron: nenhum dump" 0 "$(dumps)"
check "ocupado, prazo curto: sai 1" 1 "$(BACKUP_LOCK_WAIT=1 BACKUP_RCLONE_REMOTE=limiar-crypt:dumps run)"
check "ocupado, prazo curto: nenhum dump" 0 "$(dumps)"
wait; reset; busy 2
check "ocupado, espera o outro: sai 0" 0 "$(BACKUP_LOCK_WAIT=30 BACKUP_RCLONE_REMOTE=limiar-crypt:dumps run)"
check "ocupado, espera o outro: dump feito" 1 "$(dumps)"
wait

# A lista de contas excluídas usa a mesma checagem de destino (P-541). Roda daqui para entrar no mesmo job do CI.
echo "== test-deletions.sh"
PATH="${PATH#"$t/bin:"}" bash "$here/test-deletions.sh" || fails=$((fails + 1))

if (( fails )); then echo "$fails falha(s)"; exit 1; fi
echo "Todos os testes passaram."
