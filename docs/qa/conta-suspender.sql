-- Suspende UMA conta citada numa flag julgada procedente (P-509). Roteiro (leia antes): docs/release/ajuste-manual-de-fichas.md §11.
-- Não mexe em ficha, item, mesa nem refresh token.
--
--   -v conta=<uuid>  -v flag=<número>  -v revisor=<quem>  -v motivo='<10 a 500 caracteres, sem dado pessoal>'
--   -v confirmar=SIM (sem isto: ensaio)
--
-- Papel: limiar_owner. O limiar_app não muda users.status de propósito: uma api comprometida não suspende nem reativa ninguém.
-- O registro é uma linha flag_review (acao = suspender) que repete a decisão "procedente", então a fila não muda.
-- A chave do jogador continua guardada e recusada (403 ACCOUNT_BANNED) até a suspensão ser desfeita. Não a revogue à mão: com a
-- chave revogada o servidor responde 401, o app abre conta nova e reativar não devolve mais o acesso.
-- Recusa: flag sem decisão "procedente", conta que a flag não cita, flag ssv_invalid (qualquer um pode pôr a conta de outro nela)
-- e qualquer tipo fora da lista abaixo (ex.: refund_abuse, que suspende só a compra).
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?conta} \else \set conta '' \endif
\if :{?flag} \else \set flag '' \endif
\if :{?revisor} \else \set revisor '' \endif
\if :{?motivo} \else \set motivo '' \endif
\if :{?confirmar} \else \set confirmar '' \endif
SELECT :'confirmar' = 'SIM' AS gravar \gset

BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '30s';
SELECT set_config('limiar.conta', :'conta', true), set_config('limiar.flag', :'flag', true),
       set_config('limiar.revisor', :'revisor', true), set_config('limiar.motivo', :'motivo', true) \g /dev/null

DO $suspender$
DECLARE
  v_flag    text := current_setting('limiar.flag');
  v_revisor text := btrim(current_setting('limiar.revisor'));
  v_motivo  text := btrim(current_setting('limiar.motivo'));
  v_conta   uuid;
  v_status  text;
  v_f       security_flags%ROWTYPE;
  v_decisao text;
BEGIN
  IF current_user <> 'limiar_owner' THEN
    RAISE EXCEPTION 'RECUSADO: rode com limdono (papel limiar_owner); o papel % nao muda o status de uma conta', current_user; END IF;
  IF current_setting('limiar.conta') !~ '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$' THEN
    RAISE EXCEPTION 'RECUSADO: -v conta tem de ser o uuid da conta'; END IF;
  IF length(v_revisor) NOT BETWEEN 2 AND 40 THEN RAISE EXCEPTION 'RECUSADO: falta -v revisor (2 a 40 caracteres)'; END IF;
  IF length(v_motivo) NOT BETWEEN 10 AND 500 THEN RAISE EXCEPTION 'RECUSADO: -v motivo tem de ter de 10 a 500 caracteres'; END IF;
  v_conta := current_setting('limiar.conta')::uuid;
  IF v_flag !~ '^[0-9]{1,18}$' THEN RAISE EXCEPTION 'RECUSADO: -v flag e o numero da flag'; END IF;

  SELECT * INTO v_f FROM security_flags WHERE id = v_flag::bigint AND kind NOT IN ('flag_review', 'manual_adjust', 'purchase_admin');
  IF NOT FOUND THEN RAISE EXCEPTION 'RECUSADO: nao ha flag de revisao com o numero %', v_flag; END IF;
  IF v_f.kind = 'ssv_invalid' THEN
    RAISE EXCEPTION 'RECUSADO: ssv_invalid sozinha nao suspende; quem manda o anuncio pode por nela a conta de outra pessoa'; END IF;
  -- Lista fechada (SEC-R229-01): tipo novo só suspende depois de entrar aqui e no roteiro §11. refund_abuse suspende só a compra.
  IF v_f.kind NOT IN ('chip_dump_suspect', 'afk_farm', 'soft_play_suspect', 'guest_farm', 'purchase_transfer_suspect') THEN
    RAISE EXCEPTION 'RECUSADO: flag do tipo % nao suspende conta', v_f.kind; END IF;
  -- A mesma trava da decisão: ninguém muda a decisão desta flag no meio.
  PERFORM pg_advisory_xact_lock(hashtextextended('flag_review:' || v_f.id, 0));
  SELECT details->>'decisao' INTO v_decisao FROM security_flags
   WHERE kind = 'flag_review' AND details->>'flag_id' = v_f.id::text ORDER BY id DESC LIMIT 1;
  IF v_decisao IS DISTINCT FROM 'procedente' THEN
    RAISE EXCEPTION 'RECUSADO: a ultima decisao da flag % e %; so suspende com "procedente"', v_f.id, COALESCE(v_decisao, 'nenhuma'); END IF;
  IF NOT COALESCE(v_f.user_id = v_conta, false) AND NOT COALESCE(v_f.details->>'from' = v_conta::text, false)
     AND NOT COALESCE(v_f.details->>'to' = v_conta::text, false) AND NOT COALESCE(v_f.details->'pair' ? v_conta::text, false)
     AND NOT COALESCE(v_f.details->'accounts' ? v_conta::text, false) THEN
    RAISE EXCEPTION 'RECUSADO: a flag % nao cita a conta %', v_f.id, v_conta; END IF;

  -- Uma suspensão ou reativação por conta de cada vez.
  SELECT status INTO v_status FROM users WHERE id = v_conta FOR NO KEY UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'RECUSADO: nao existe a conta %', v_conta; END IF;
  IF v_status = 'banned' THEN
    RAISE NOTICE 'JA SUSPENSA: nada mudou agora';
    RETURN;
  END IF;
  IF v_status <> 'active' THEN RAISE EXCEPTION 'RECUSADO: a conta esta com status %', v_status; END IF;

  IF v_f.kind IN ('soft_play_suspect', 'guest_farm') THEN
    RAISE NOTICE 'AVISO: % sozinha nunca suspende. Ha outra flag das mesmas contas? Confira em conta-situacao.sql, quadro S3', v_f.kind; END IF;
  UPDATE users SET status = 'banned' WHERE id = v_conta;
  INSERT INTO security_flags (user_id, kind, details)
  VALUES (v_conta, 'flag_review', jsonb_build_object('subject', 'suspend:' || v_conta, 'acao', 'suspender', 'conta', v_conta,
    'flag_id', v_f.id, 'flag_kind', v_f.kind, 'decisao', v_decisao, 'revisor', v_revisor, 'motivo', v_motivo));
  RAISE NOTICE 'SUSPENSA: conta %, flag %. A api corta o acesso aberto em ate 30 segundos',
    v_conta, v_f.id;
END
$suspender$;

\echo '== depois (dentro da transacao) =='
SELECT u.id AS conta, u.status, w.balance AS saldo, (SELECT e.stack FROM table_escrow e WHERE e.user_id = u.id) AS em_mesa,
       (SELECT count(*) FROM refresh_tokens t WHERE t.user_id = u.id AND t.revoked_at IS NULL AND t.expires_at > now()) AS chaves_validas
FROM users u LEFT JOIN wallets w ON w.user_id = u.id WHERE u.id = :'conta'::uuid;

\if :gravar
COMMIT;
\echo 'GRAVADO (se saiu JA SUSPENSA acima, ja estava).'
\else
ROLLBACK;
\echo 'ENSAIO: nada foi gravado. Se o resultado acima esta certo, repita o comando com -v confirmar=SIM'
\endif
