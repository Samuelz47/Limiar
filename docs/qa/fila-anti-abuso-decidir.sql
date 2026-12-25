-- Grava a decisão de revisão de uma flag de 04 A5 (P-156). A flag não muda: a decisão é uma linha nova de security_flags
-- (kind = 'flag_review'), e a última vale. Não bane, não tira ficha. Roteiro: docs/release/ajuste-manual-de-fichas.md §9.
--
--   -v flag=<id>  -v decisao=<improcedente|acompanhar|procedente>  -v revisor=<quem>  -v motivo='<10 a 500 caracteres>'
--   -v confirmar=SIM (sem isto: ensaio)
--
-- Papel: limiar_app (só INSERT e SELECT em security_flags; nem ele edita ou apaga uma flag).
\set ON_ERROR_STOP on
\pset footer off
\if :{?flag} \else \set flag '' \endif
\if :{?decisao} \else \set decisao '' \endif
\if :{?revisor} \else \set revisor '' \endif
\if :{?motivo} \else \set motivo '' \endif
\if :{?confirmar} \else \set confirmar '' \endif
SELECT :'confirmar' = 'SIM' AS gravar \gset

BEGIN;
SET LOCAL lock_timeout = '5s';
SELECT set_config('limiar.flag', :'flag', true), set_config('limiar.decisao', :'decisao', true),
       set_config('limiar.revisor', :'revisor', true), set_config('limiar.motivo', :'motivo', true) \g /dev/null

DO $decidir$
DECLARE
  v_flag    text := current_setting('limiar.flag');
  v_decisao text := current_setting('limiar.decisao');
  v_revisor text := btrim(current_setting('limiar.revisor'));
  v_motivo  text := btrim(current_setting('limiar.motivo'));
  v_f       security_flags%ROWTYPE;
  v_ultima  jsonb;
BEGIN
  IF v_flag !~ '^[0-9]{1,18}$' THEN RAISE EXCEPTION 'RECUSADO: -v flag e o numero da flag'; END IF;
  IF v_decisao NOT IN ('improcedente', 'acompanhar', 'procedente') THEN
    RAISE EXCEPTION 'RECUSADO: -v decisao e improcedente, acompanhar ou procedente'; END IF;
  IF length(v_revisor) NOT BETWEEN 2 AND 40 THEN RAISE EXCEPTION 'RECUSADO: falta -v revisor (2 a 40 caracteres)'; END IF;
  IF length(v_motivo) NOT BETWEEN 10 AND 500 THEN RAISE EXCEPTION 'RECUSADO: -v motivo tem de ter de 10 a 500 caracteres'; END IF;
  SELECT * INTO v_f FROM security_flags WHERE id = v_flag::bigint AND kind NOT IN ('flag_review', 'manual_adjust', 'purchase_admin');
  IF NOT FOUND THEN RAISE EXCEPTION 'RECUSADO: nao ha flag de revisao com o numero %', v_flag; END IF;
  PERFORM pg_advisory_xact_lock(hashtextextended('flag_review:' || v_f.id, 0));
  SELECT details INTO v_ultima FROM security_flags
   WHERE kind = 'flag_review' AND details->>'flag_id' = v_f.id::text ORDER BY id DESC LIMIT 1;
  IF v_ultima->>'decisao' = v_decisao AND v_ultima->>'motivo' = v_motivo THEN
    RAISE NOTICE 'JA DECIDIDA assim: nada mudou agora';
    RETURN;
  END IF;
  INSERT INTO security_flags (user_id, kind, details)
  VALUES (v_f.user_id, 'flag_review', jsonb_build_object('subject', 'review:' || v_f.id, 'flag_id', v_f.id, 'flag_kind', v_f.kind,
    'decisao', v_decisao, 'revisor', v_revisor, 'motivo', v_motivo));
  RAISE NOTICE 'DECISAO da flag % (%): % (antes: %)', v_f.id, v_f.kind, v_decisao, COALESCE(v_ultima->>'decisao', 'nenhuma');
END
$decidir$;

\if :gravar
COMMIT;
\echo 'GRAVADO.'
\else
ROLLBACK;
\echo 'ENSAIO: nada foi gravado. Se esta certo, repita o comando com -v confirmar=SIM'
\endif
