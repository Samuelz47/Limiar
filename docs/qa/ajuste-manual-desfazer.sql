-- Desfaz UM ajuste de ajuste-manual.sql com outro lançamento, de valor contrário (o ledger nunca perde linha).
-- Roteiro: docs/release/ajuste-manual-de-fichas.md §7.
--
--   -v chave=<adjust:mesa:conta:n>  -v operador=<quem>  -v motivo='<10 a 500 caracteres>'  -v confirmar=SIM (sem isto: ensaio)
--
-- Papel: limiar_app. Chave: revert:{chave}, uma vez por ajuste. O pendente da mesa volta ao que era; o ajuste certo sai
-- depois por ajuste-manual.sql com o n seguinte.
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?chave} \else \set chave '' \endif
\if :{?operador} \else \set operador '' \endif
\if :{?motivo} \else \set motivo '' \endif
\if :{?confirmar} \else \set confirmar '' \endif
SELECT :'confirmar' = 'SIM' AS gravar \gset

BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '30s';
SELECT set_config('limiar.chave', :'chave', true), set_config('limiar.operador', :'operador', true),
       set_config('limiar.motivo', :'motivo', true) \g /dev/null

DO $desfazer$
DECLARE
  v_chave    text := current_setting('limiar.chave');
  v_operador text := btrim(current_setting('limiar.operador'));
  v_motivo   text := btrim(current_setting('limiar.motivo'));
  v_orig     chip_ledger%ROWTYPE;
  v_saldo    bigint;
  v_antes    bigint;
  v_antes_saldo bigint;
BEGIN
  IF length(v_operador) NOT BETWEEN 2 AND 40 THEN RAISE EXCEPTION 'RECUSADO: falta -v operador (2 a 40 caracteres)'; END IF;
  IF length(v_motivo) NOT BETWEEN 10 AND 500 THEN RAISE EXCEPTION 'RECUSADO: -v motivo tem de ter de 10 a 500 caracteres'; END IF;
  SELECT * INTO v_orig FROM chip_ledger WHERE idempotency_key = v_chave AND reason = 'admin_adjust' AND v_chave LIKE 'adjust:%';
  IF NOT FOUND OR v_orig.ref_id IS NULL THEN RAISE EXCEPTION 'RECUSADO: nao ha ajuste de mesa com a chave "%"', v_chave; END IF;

  PERFORM pg_advisory_xact_lock(hashtextextended('adjust:' || v_orig.ref_id, 0));
  IF EXISTS (SELECT 1 FROM chip_ledger WHERE idempotency_key = 'revert:' || v_chave) THEN
    RAISE NOTICE 'JA DESFEITO: nada mudou agora (chave revert:%)', v_chave;
    RETURN;
  END IF;

  SELECT balance INTO v_saldo FROM wallets WHERE user_id = v_orig.user_id FOR UPDATE;
  v_antes_saldo := v_saldo;
  IF v_saldo - v_orig.delta < 0 THEN
    RAISE EXCEPTION 'RECUSADO: desfazer % com saldo % deixaria a carteira negativa', v_orig.delta, v_saldo; END IF;
  SELECT (SELECT COALESCE(-sum(delta), 0) FROM chip_ledger
           WHERE ref_id = v_orig.ref_id AND reason IN ('table_buyin', 'table_cashout', 'crash_refund'))
       + (SELECT COALESCE(-sum(delta), 0) FROM house_ledger WHERE ref_id = v_orig.ref_id)
       - (SELECT COALESCE(sum(stack), 0) FROM table_escrow WHERE table_id = v_orig.ref_id)
       - (SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE ref_id = v_orig.ref_id AND reason = 'admin_adjust')
    INTO v_antes;

  UPDATE wallets SET balance = balance - v_orig.delta, updated_at = now() WHERE user_id = v_orig.user_id RETURNING balance INTO v_saldo;
  INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
  VALUES (v_orig.user_id, -v_orig.delta, v_saldo, 'admin_adjust', v_orig.ref_id, 'revert:' || v_chave);
  -- Desfazer um débito credita: a dívida de um reembolso de compra abate primeiro (03 §3.9.8).
  IF v_orig.delta < 0 THEN v_saldo := limiar_settle_chip_debt(v_orig.user_id, 'revert:' || v_chave); END IF;
  INSERT INTO security_flags (user_id, kind, details)
  VALUES (v_orig.user_id, 'manual_adjust', jsonb_build_object('subject', 'revert:' || v_chave, 'acao', 'desfazer',
    'chave', 'revert:' || v_chave, 'mesa', v_orig.ref_id, 'valor', -v_orig.delta, 'pendente_antes', v_antes,
    'pendente_depois', v_antes + v_orig.delta, 'operador', v_operador, 'motivo', v_motivo, 'papel', current_user));
  RAISE NOTICE 'DESFEITO %: conta %, valor %, saldo % -> %; pendente da mesa % -> %',
    v_chave, v_orig.user_id, -v_orig.delta, v_antes_saldo, v_saldo, v_antes, v_antes + v_orig.delta;
END
$desfazer$;

\if :gravar
COMMIT;
\echo 'GRAVADO. Rode o diagnostico da mesa outra vez.'
\else
ROLLBACK;
\echo 'ENSAIO: nada foi gravado. Se a linha DESFEITO acima esta certa, repita o comando com -v confirmar=SIM'
\endif
