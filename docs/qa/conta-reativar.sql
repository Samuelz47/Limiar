-- Reativa UMA conta suspensa pelo conta-suspender.sql (P-509). Roteiro: docs/release/ajuste-manual-de-fichas.md §11.
--
--   -v conta=<uuid>  -v revisor=<quem>  -v motivo='<10 a 500 caracteres, sem dado pessoal>'  -v confirmar=SIM (sem isto: ensaio)
--
-- Papel: limiar_owner. Volta o status para active. A suspensão não derruba mais a chave (refresh) do jogador (P-565, D-197): ela
-- só é recusada enquanto durar, então o app volta sozinho à mesma conta. As que uma versão antiga da api derrubou por causa da
-- suspensão são devolvidas aqui. Chave que caiu por outro motivo (rotação, reuso) ou venceu continua morta. Não mexe em ficha.
-- O registro repete a última decisão da flag: para mudá-la, use fila-anti-abuso-decidir.sql.
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?conta} \else \set conta '' \endif
\if :{?revisor} \else \set revisor '' \endif
\if :{?motivo} \else \set motivo '' \endif
\if :{?confirmar} \else \set confirmar '' \endif
SELECT :'confirmar' = 'SIM' AS gravar \gset

BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '30s';
SELECT set_config('limiar.conta', :'conta', true),
       set_config('limiar.revisor', :'revisor', true), set_config('limiar.motivo', :'motivo', true) \g /dev/null

DO $reativar$
DECLARE
  v_revisor text := btrim(current_setting('limiar.revisor'));
  v_motivo  text := btrim(current_setting('limiar.motivo'));
  v_conta   uuid;
  v_status  text;
  v_s       jsonb;  -- a última suspensão
  v_decisao text;
  v_chaves  int;
BEGIN
  IF current_user <> 'limiar_owner' THEN
    RAISE EXCEPTION 'RECUSADO: rode com limdono (papel limiar_owner); o papel % nao muda o status de uma conta', current_user; END IF;
  IF current_setting('limiar.conta') !~ '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$' THEN
    RAISE EXCEPTION 'RECUSADO: -v conta tem de ser o uuid da conta'; END IF;
  IF length(v_revisor) NOT BETWEEN 2 AND 40 THEN RAISE EXCEPTION 'RECUSADO: falta -v revisor (2 a 40 caracteres)'; END IF;
  IF length(v_motivo) NOT BETWEEN 10 AND 500 THEN RAISE EXCEPTION 'RECUSADO: -v motivo tem de ter de 10 a 500 caracteres'; END IF;
  v_conta := current_setting('limiar.conta')::uuid;

  -- Uma suspensão ou reativação por conta de cada vez.
  SELECT status INTO v_status FROM users WHERE id = v_conta FOR NO KEY UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'RECUSADO: nao existe a conta %', v_conta; END IF;
  IF v_status = 'active' THEN
    RAISE NOTICE 'JA ATIVA: nada mudou agora';
    RETURN;
  END IF;
  IF v_status <> 'banned' THEN RAISE EXCEPTION 'RECUSADO: a conta esta com status %', v_status; END IF;
  SELECT details INTO v_s FROM security_flags
   WHERE kind = 'flag_review' AND details->>'acao' = 'suspender' AND details->>'conta' = v_conta::text ORDER BY id DESC LIMIT 1;
  IF NOT FOUND THEN RAISE EXCEPTION 'RECUSADO: nao ha registro de suspensao da conta %; chame o Security', v_conta; END IF;
  PERFORM pg_advisory_xact_lock(hashtextextended('flag_review:' || (v_s->>'flag_id'), 0));
  SELECT details->>'decisao' INTO v_decisao FROM security_flags
   WHERE kind = 'flag_review' AND details->>'flag_id' = v_s->>'flag_id' ORDER BY id DESC LIMIT 1;

  UPDATE users SET status = 'active' WHERE id = v_conta;
  UPDATE refresh_tokens SET revoked_at = NULL, revoked_reason = NULL
   WHERE user_id = v_conta AND revoked_reason = 'banned' AND expires_at > now();
  SELECT count(*) INTO v_chaves FROM refresh_tokens WHERE user_id = v_conta AND revoked_at IS NULL AND expires_at > now();
  INSERT INTO security_flags (user_id, kind, details)
  VALUES (v_conta, 'flag_review', jsonb_build_object('subject', 'unsuspend:' || v_conta, 'acao', 'reativar', 'conta', v_conta,
    'flag_id', v_s->'flag_id', 'flag_kind', v_s->'flag_kind', 'decisao', v_decisao, 'chaves', v_chaves, 'revisor', v_revisor, 'motivo', v_motivo));
  RAISE NOTICE 'REATIVADA: conta %, % chave(s) valida(s) (0 = o jogador nao entra mais nela sem o perfil da loja)', v_conta, v_chaves;
END
$reativar$;

\echo '== depois (dentro da transacao) =='
SELECT u.id AS conta, u.status, w.balance AS saldo, (SELECT e.stack FROM table_escrow e WHERE e.user_id = u.id) AS em_mesa,
       (SELECT count(*) FROM refresh_tokens t WHERE t.user_id = u.id AND t.revoked_at IS NULL AND t.expires_at > now()) AS chaves_validas
FROM users u LEFT JOIN wallets w ON w.user_id = u.id WHERE u.id = :'conta'::uuid;

\if :gravar
COMMIT;
\echo 'GRAVADO (se saiu JA ATIVA acima, ja estava).'
\else
ROLLBACK;
\echo 'ENSAIO: nada foi gravado. Se o resultado acima esta certo, repita o comando com -v confirmar=SIM'
\endif
