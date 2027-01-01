-- Desfaz UMA decisão sobre uma denúncia do social (S1-T10; docs/03 §3.10.10). Roteiro: docs/release/moderacao.md.
-- A denúncia volta para a lista se não sobrar outra decisão nela. O registro antigo fica: desfazer é uma linha nova.
--
--   -v denuncia=<codigo>  -v decisao=<sem-acao|apagar-nick|suspender-social>  -v revisor=<quem>  -v motivo='<10 a 500 caracteres>'
--   -v confirmar=SIM (sem isto: ensaio)
--
-- Papel: limiar_owner. Se outra denúncia também suspendeu a conta ou apagou o nick, vale o que ela decidiu.
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?denuncia} \else \set denuncia '' \endif
\if :{?decisao} \else \set decisao '' \endif
\if :{?revisor} \else \set revisor '' \endif
\if :{?motivo} \else \set motivo '' \endif
\if :{?confirmar} \else \set confirmar '' \endif
SELECT :'confirmar' = 'SIM' AS gravar \gset

BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '30s';
SET LOCAL TIME ZONE INTERVAL '-03:00' HOUR TO MINUTE;
SELECT set_config('limiar.denuncia', lower(btrim(:'denuncia')), true), set_config('limiar.decisao', :'decisao', true),
       set_config('limiar.revisor', :'revisor', true), set_config('limiar.motivo', :'motivo', true) \g /dev/null

DO $desfazer$
DECLARE
  v_codigo  text := current_setting('limiar.denuncia');
  v_decisao text := current_setting('limiar.decisao');
  v_revisor text := btrim(current_setting('limiar.revisor'));
  v_motivo  text := btrim(current_setting('limiar.motivo'));
  v_acao    text;
  v_ids     uuid[];
  v_u       users%ROWTYPE;
  v_d       social_moderation%ROWTYPE;
  v_outra   boolean;
BEGIN
  IF current_user <> 'limiar_owner' THEN RAISE EXCEPTION 'RECUSADO: rode com o comando mod do roteiro'; END IF;
  IF v_codigo !~ '^[0-9a-f]{8}[0-9a-f-]{0,28}$' THEN
    RAISE EXCEPTION 'RECUSADO: -v denuncia e o codigo de 8 letras e numeros que aparece na lista'; END IF;
  v_acao := CASE v_decisao WHEN 'sem-acao' THEN 'no_action' WHEN 'apagar-nick' THEN 'erase_nickname' WHEN 'suspender-social' THEN 'suspend_social' END;
  IF v_acao IS NULL THEN RAISE EXCEPTION 'RECUSADO: -v decisao e a que vai ser desfeita: sem-acao, apagar-nick ou suspender-social'; END IF;
  IF length(v_revisor) NOT BETWEEN 2 AND 40 THEN RAISE EXCEPTION 'RECUSADO: falta -v revisor (2 a 40 caracteres)'; END IF;
  IF length(v_motivo) NOT BETWEEN 10 AND 500 THEN RAISE EXCEPTION 'RECUSADO: -v motivo tem de ter de 10 a 500 caracteres'; END IF;

  -- Pelo registro, e não pela denúncia: ela sai no máximo aos 180 dias, e a suspensão sem prazo continua podendo ser desfeita.
  v_ids := ARRAY(SELECT DISTINCT report_id FROM social_moderation WHERE starts_with(report_id::text, v_codigo));
  IF cardinality(v_ids) = 0 THEN RAISE EXCEPTION 'RECUSADO: nao ha decisao sobre a denuncia % (depois do prazo de guarda, ela sai)', v_codigo; END IF;
  IF cardinality(v_ids) > 1 THEN RAISE EXCEPTION 'RECUSADO: ha mais de uma denuncia com esse comeco; copie o codigo inteiro da lista'; END IF;

  SELECT u.* INTO v_u FROM users u WHERE u.id = (SELECT subject FROM social_moderation WHERE report_id = v_ids[1] LIMIT 1) FOR NO KEY UPDATE;
  SELECT * INTO v_d FROM social_moderation WHERE report_id = v_ids[1] AND action = v_acao ORDER BY id DESC LIMIT 1;
  IF NOT FOUND THEN RAISE EXCEPTION 'RECUSADO: a denuncia % nao teve a decisao %', v_codigo, v_decisao; END IF;
  IF EXISTS (SELECT 1 FROM social_moderation WHERE undoes = v_d.id) THEN
    RAISE NOTICE 'JA DESFEITA: nada mudou agora';
    RETURN;
  END IF;

  INSERT INTO social_moderation (report_id, subject, action, undoes, operator, reason)
  VALUES (v_d.report_id, v_d.subject, 'undo', v_d.id, v_revisor, v_motivo);

  IF v_u.status <> 'deleted' AND v_acao = 'suspend_social' THEN
    UPDATE users SET social_suspended_until =
      (SELECT max(until) FROM social_moderation_active WHERE subject = v_u.id AND action = 'suspend_social' AND until > now()) WHERE id = v_u.id;
  ELSIF v_u.status <> 'deleted' AND v_acao = 'erase_nickname' THEN
    -- O nick não volta se outra decisão em vigor o apagou, antes ou depois desta.
    v_outra := EXISTS (SELECT 1 FROM social_moderation_active
                        WHERE subject = v_u.id AND action = 'erase_nickname' AND (id > v_d.id OR lower(nickname) = lower(v_d.nickname)));
    IF v_u.nickname IS NOT NULL THEN RAISE NOTICE 'AVISO: o jogador ja escolheu outro nick, e fica com ele';
    ELSIF v_outra THEN RAISE NOTICE 'AVISO: outra denuncia tambem apagou o nick; ele nao volta';
    ELSIF v_d.nickname IS NULL THEN RAISE NOTICE 'AVISO: a conta ja estava sem nick quando a decisao saiu; nao ha o que devolver';
    ELSE UPDATE users SET nickname = v_d.nickname WHERE id = v_u.id; END IF;
  END IF;
  RAISE NOTICE 'DESFEITA: % da denuncia %', v_decisao, left(v_d.report_id::text, 8);
  IF EXISTS (SELECT 1 FROM social_reports_open WHERE id = v_d.report_id) THEN
    RAISE NOTICE 'A denuncia voltou para a lista: decida de novo (sem-acao, se foi engano)'; END IF;
END
$desfazer$;

\echo '== Como a conta fica =='
\x on
SELECT u.nickname AS nick,
       CASE WHEN u.social_suspended_until = 'infinity' THEN 'suspenso sem prazo'
            WHEN u.social_suspended_until > now() THEN 'suspenso ate ' || to_char(u.social_suspended_until, 'DD/MM/YYYY HH24:MI') ELSE 'normal' END AS social
FROM users u WHERE u.id = (SELECT subject FROM social_moderation WHERE starts_with(report_id::text, current_setting('limiar.denuncia')) LIMIT 1);
\x off

\if :gravar
COMMIT;
\echo 'GRAVADO (se saiu JA DESFEITA acima, ja estava).'
\else
ROLLBACK;
\echo 'ENSAIO: nada foi gravado. Se esta certo, repita o comando com -v confirmar=SIM'
\endif
