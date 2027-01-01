-- Decide UMA denúncia do social (S1-T10; docs/03 §3.10.10). Roteiro (leia antes): docs/release/moderacao.md.
-- Não mexe em ficha, compra, partida nem login.
--
--   -v denuncia=<codigo>  -v decisao=<sem-acao|apagar-nick|suspender-social>
--   -v dias=<n>           só no suspender-social, e obrigatório: 1 a 365 ou sem-prazo
--   -v revisor=<quem>     -v motivo='<10 a 500 caracteres, sem dado pessoal nem o nick>'
--   -v confirmar=SIM (sem isto: ensaio)
--
-- Papel: limiar_owner. O registro (social_moderation) não se edita: desfazer é outra linha (desfazer.sql).
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?denuncia} \else \set denuncia '' \endif
\if :{?decisao} \else \set decisao '' \endif
\if :{?dias} \else \set dias '' \endif
\if :{?revisor} \else \set revisor '' \endif
\if :{?motivo} \else \set motivo '' \endif
\if :{?confirmar} \else \set confirmar '' \endif
SELECT :'confirmar' = 'SIM' AS gravar \gset

BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '30s';
SET LOCAL TIME ZONE INTERVAL '-03:00' HOUR TO MINUTE;
SELECT set_config('limiar.denuncia', lower(btrim(:'denuncia')), true), set_config('limiar.decisao', :'decisao', true),
       set_config('limiar.dias', :'dias', true), set_config('limiar.revisor', :'revisor', true),
       set_config('limiar.motivo', :'motivo', true) \g /dev/null

DO $decidir$
DECLARE
  v_codigo  text := current_setting('limiar.denuncia');
  v_decisao text := current_setting('limiar.decisao');
  v_dias    text := current_setting('limiar.dias');
  v_revisor text := btrim(current_setting('limiar.revisor'));
  v_motivo  text := btrim(current_setting('limiar.motivo'));
  v_acao    text;
  v_n       integer;
  v_prazo   integer;
  v_ate     timestamptz;
  v_r       social_reports%ROWTYPE;
  v_u       users%ROWTYPE;
  v_antes   social_moderation_active%ROWTYPE;
BEGIN
  IF current_user <> 'limiar_owner' THEN RAISE EXCEPTION 'RECUSADO: rode com o comando mod do roteiro'; END IF;
  IF v_codigo !~ '^[0-9a-f]{8}[0-9a-f-]{0,28}$' THEN
    RAISE EXCEPTION 'RECUSADO: -v denuncia e o codigo de 8 letras e numeros que aparece na lista'; END IF;
  v_acao := CASE v_decisao WHEN 'sem-acao' THEN 'no_action' WHEN 'apagar-nick' THEN 'erase_nickname' WHEN 'suspender-social' THEN 'suspend_social' END;
  IF v_acao IS NULL THEN RAISE EXCEPTION 'RECUSADO: -v decisao e sem-acao, apagar-nick ou suspender-social'; END IF;
  IF length(v_revisor) NOT BETWEEN 2 AND 40 THEN RAISE EXCEPTION 'RECUSADO: falta -v revisor (2 a 40 caracteres)'; END IF;
  IF length(v_motivo) NOT BETWEEN 10 AND 500 THEN RAISE EXCEPTION 'RECUSADO: -v motivo tem de ter de 10 a 500 caracteres'; END IF;
  IF v_acao <> 'suspend_social' THEN
    IF v_dias <> '' THEN RAISE EXCEPTION 'RECUSADO: % nao leva -v dias', v_decisao; END IF;
  ELSIF v_dias = 'sem-prazo' THEN v_ate := 'infinity';
  ELSE
    IF v_dias !~ '^[0-9]{1,3}$' OR v_dias::integer NOT BETWEEN 1 AND 365 THEN
      RAISE EXCEPTION 'RECUSADO: -v dias vai de 1 a 365, ou sem-prazo'; END IF;
    v_prazo := v_dias::integer;
    v_ate := now() + make_interval(days => v_prazo);
  END IF;

  SELECT count(*) INTO v_n FROM social_reports WHERE starts_with(id::text, v_codigo);
  IF v_n = 0 THEN RAISE EXCEPTION 'RECUSADO: nao ha denuncia com o codigo %', v_codigo; END IF;
  IF v_n > 1 THEN RAISE EXCEPTION 'RECUSADO: ha mais de uma denuncia com esse comeco; copie o codigo inteiro da lista'; END IF;
  SELECT * INTO v_r FROM social_reports WHERE starts_with(id::text, v_codigo);

  -- A mesma trava da api e da exclusão: a linha da conta. Só depois dela se lê o que já foi decidido.
  SELECT * INTO v_u FROM users WHERE id = v_r.subject FOR NO KEY UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'RECUSADO: a denuncia nao aponta mais uma conta'; END IF;

  SELECT r.* INTO v_r FROM social_reports r WHERE r.id = v_r.id AND r.subject = v_u.id FOR KEY SHARE;
  IF NOT FOUND THEN RAISE EXCEPTION 'RECUSADO: nao ha denuncia com o codigo %', v_codigo; END IF;

  SELECT * INTO v_antes FROM social_moderation_active WHERE report_id = v_r.id AND action = v_acao;
  IF FOUND THEN
    IF v_acao = 'suspend_social' AND v_antes.days IS DISTINCT FROM v_prazo THEN
      RAISE EXCEPTION 'RECUSADO: ja decidida assim com outro prazo; desfaca a decisao antes (desfazer.sql)'; END IF;
    RAISE NOTICE 'JA DECIDIDA assim: nada mudou agora';
    IF v_acao = 'erase_nickname' AND v_u.nickname IS NOT NULL THEN
      RAISE NOTICE 'AVISO: o jogador ja escolheu outro nick, "%". Se ele tambem ofende, desfaca esta decisao e decida de novo', v_u.nickname; END IF;
    RETURN;
  END IF;
  IF EXISTS (SELECT 1 FROM social_moderation_active WHERE report_id = v_r.id AND 'no_action' IN (action, v_acao)) THEN
    RAISE EXCEPTION 'RECUSADO: sem-acao nao combina com outra decisao; desfaca a anterior antes (desfazer.sql)'; END IF;
  IF v_acao <> 'no_action' AND v_u.status = 'deleted' THEN
    RAISE EXCEPTION 'RECUSADO: a conta foi excluida e ja nao tem nick nem amigos; use sem-acao'; END IF;

  IF v_acao = 'erase_nickname' THEN
    IF v_u.nickname IS NULL THEN RAISE NOTICE 'AVISO: a conta ja esta sem nick; fica so o registro';
    ELSIF v_u.nickname IS DISTINCT FROM v_r.nickname THEN
      RAISE NOTICE 'AVISO: o nick mudou depois da denuncia. Era "%", agora e "%", e e este que sai', v_r.nickname, v_u.nickname; END IF;
    -- O anterior sai junto: os amigos ainda o veriam por alguns dias. A espera entre trocas zera: ele escolhe outro na mesma hora.
    UPDATE users SET nickname = NULL, previous_nickname = NULL, previous_nickname_until = NULL,
                     nickname_next_change_at = NULL WHERE id = v_u.id;
  ELSIF v_acao = 'suspend_social' THEN
    UPDATE users SET social_suspended_until = greatest(social_suspended_until, v_ate) WHERE id = v_u.id;
  END IF;
  INSERT INTO social_moderation (report_id, subject, action, days, until, nickname, operator, reason)
  VALUES (v_r.id, v_u.id, v_acao, v_prazo, v_ate, CASE v_acao WHEN 'erase_nickname' THEN v_u.nickname END, v_revisor, v_motivo);
  RAISE NOTICE 'DECISAO da denuncia %: % %', left(v_r.id::text, 8), v_decisao,
    CASE WHEN v_ate = 'infinity' THEN '(sem prazo)' WHEN v_ate IS NOT NULL THEN '(ate ' || to_char(v_ate, 'DD/MM/YYYY HH24:MI') || ')' ELSE '' END;
END
$decidir$;

\echo '== Como a conta fica =='
\x on
SELECT u.nickname AS nick,
       CASE WHEN u.social_suspended_until = 'infinity' THEN 'suspenso sem prazo'
            WHEN u.social_suspended_until > now() THEN 'suspenso ate ' || to_char(u.social_suspended_until, 'DD/MM/YYYY HH24:MI') ELSE 'normal' END AS social,
       (SELECT count(*) FROM social_reports_open o WHERE o.subject = u.id) AS outras_denuncias_abertas
FROM social_reports r JOIN users u ON u.id = r.subject WHERE starts_with(r.id::text, current_setting('limiar.denuncia'));
\x off

\if :gravar
COMMIT;
\echo 'GRAVADO (se saiu JA DECIDIDA acima, ja estava).'
\else
ROLLBACK;
\echo 'ENSAIO: nada foi gravado. Se esta certo, repita o comando com -v confirmar=SIM'
\endif
