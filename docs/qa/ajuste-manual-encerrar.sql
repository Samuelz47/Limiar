-- Registra que o pendente de uma mesa fica SEM ajuste (fichas de bot, contribuição de quem abandonou a mão anulada, débito
-- que o operador decidiu não cobrar). Não mexe em ficha nenhuma: só grava o registro em security_flags.
-- Roteiro: docs/release/ajuste-manual-de-fichas.md §6.
--
--   -v mesa=<id>  -v pendente=<o valor do diagnostico>  -v operador=<quem>  -v motivo='<10 a 500 caracteres>'
--   -v confirmar=SIM (sem isto: ensaio)
\set ON_ERROR_STOP on
\pset footer off
\if :{?mesa} \else \set mesa '' \endif
\if :{?pendente} \else \set pendente '' \endif
\if :{?operador} \else \set operador '' \endif
\if :{?motivo} \else \set motivo '' \endif
\if :{?confirmar} \else \set confirmar '' \endif
SELECT :'confirmar' = 'SIM' AS gravar \gset

BEGIN;
SET LOCAL lock_timeout = '5s';
SELECT set_config('limiar.mesa', :'mesa', true), set_config('limiar.pendente', :'pendente', true),
       set_config('limiar.operador', :'operador', true), set_config('limiar.motivo', :'motivo', true) \g /dev/null

DO $encerrar$
DECLARE
  v_mesa     text := current_setting('limiar.mesa');
  v_operador text := btrim(current_setting('limiar.operador'));
  v_motivo   text := btrim(current_setting('limiar.motivo'));
  v_pendente bigint;
BEGIN
  IF length(v_operador) NOT BETWEEN 2 AND 40 THEN RAISE EXCEPTION 'RECUSADO: falta -v operador (2 a 40 caracteres)'; END IF;
  IF length(v_motivo) NOT BETWEEN 10 AND 500 THEN RAISE EXCEPTION 'RECUSADO: -v motivo tem de ter de 10 a 500 caracteres'; END IF;
  PERFORM pg_advisory_xact_lock(hashtextextended('adjust:' || v_mesa, 0));
  IF EXISTS (SELECT 1 FROM table_escrow WHERE table_id = v_mesa) THEN
    RAISE EXCEPTION 'RECUSADO: a mesa % ainda tem escrow; espere', v_mesa; END IF;
  SELECT (SELECT COALESCE(-sum(delta), 0) FROM chip_ledger
           WHERE ref_id = v_mesa AND reason IN ('table_buyin', 'table_cashout', 'crash_refund'))
       + (SELECT COALESCE(-sum(delta), 0) FROM house_ledger WHERE ref_id = v_mesa)
       - (SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE ref_id = v_mesa AND reason = 'admin_adjust')
    INTO v_pendente;
  IF v_pendente = 0 THEN RAISE EXCEPTION 'RECUSADO: a mesa "%" nao tem pendente', v_mesa; END IF;
  IF v_pendente::text <> current_setting('limiar.pendente') THEN
    RAISE EXCEPTION 'RECUSADO: o pendente da mesa e %, e nao "%"; refaca o diagnostico', v_pendente, current_setting('limiar.pendente'); END IF;
  IF v_pendente = (SELECT (details->>'pendente_depois')::numeric FROM security_flags
                    WHERE kind = 'manual_adjust' AND details->>'mesa' = v_mesa ORDER BY id DESC LIMIT 1)
     AND 'encerrar' = (SELECT details->>'acao' FROM security_flags
                    WHERE kind = 'manual_adjust' AND details->>'mesa' = v_mesa ORDER BY id DESC LIMIT 1) THEN
    RAISE NOTICE 'JA ENCERRADA com pendente %: nada mudou agora', v_pendente;
    RETURN;
  END IF;
  INSERT INTO security_flags (user_id, kind, details)
  VALUES (NULL, 'manual_adjust', jsonb_build_object('subject', 'encerrar:' || v_mesa, 'acao', 'encerrar', 'mesa', v_mesa, 'valor', 0,
    'pendente_antes', v_pendente, 'pendente_depois', v_pendente, 'operador', v_operador, 'motivo', v_motivo, 'papel', current_user));
  RAISE NOTICE 'ENCERRADA sem ajuste: mesa %, pendente % (nenhuma ficha mudou)', v_mesa, v_pendente;
END
$encerrar$;

\if :gravar
COMMIT;
\echo 'GRAVADO.'
\else
ROLLBACK;
\echo 'ENSAIO: nada foi gravado. Se esta certo, repita o comando com -v confirmar=SIM'
\endif
