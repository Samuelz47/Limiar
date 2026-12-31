-- Denúncias do social (S1-T10; docs/03 §3.10.10). SÓ LEITURA. Roteiro: docs/release/moderacao.md.
--
--   sem parâmetro          as abertas (sem decisão em vigor), da mais antiga para a mais nova
--   -v denuncia=<codigo>   a conta denunciada: situação, todas as denúncias contra ela e as decisões
--   -v conta=<uuid>        o mesmo, pelo código da conta (quando é o jogador que escreve)
--
-- Nunca mostra quem denunciou: só quantas pessoas. Papel: limiar_owner (o limiar_app não lê denúncia nem decisão). Hora de Brasília.
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?denuncia} \set pediu 1 \else \set denuncia '' \endif
\if :{?conta} \set pediu 1 \else \set conta '' \endif
\if :{?pediu} \else \set pediu 0 \endif
SELECT btrim(:'denuncia') AS denuncia, btrim(:'conta') AS conta \gset

BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL TIME ZONE INTERVAL '-03:00' HOUR TO MINUTE;
SELECT set_config('limiar.denuncia', lower(:'denuncia'), true), set_config('limiar.conta', :'conta', true), set_config('limiar.pediu', :'pediu', true) \g /dev/null

DO $conferir$
DECLARE v_n integer;
BEGIN
  IF current_user <> 'limiar_owner' THEN RAISE EXCEPTION 'RECUSADO: rode com o comando mod do roteiro'; END IF;
  -- Codigo em branco casaria com todas as denuncias (SEC-S1-58).
  IF current_setting('limiar.pediu') = '1' AND current_setting('limiar.denuncia') = '' AND current_setting('limiar.conta') = '' THEN
    RAISE EXCEPTION 'RECUSADO: o codigo veio em branco'; END IF;
  IF current_setting('limiar.conta') <> '' AND current_setting('limiar.conta') !~ '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$' THEN
    RAISE EXCEPTION 'RECUSADO: -v conta tem de ser o codigo completo da conta'; END IF;
  IF current_setting('limiar.denuncia') <> '' THEN
    IF current_setting('limiar.denuncia') !~ '^[0-9a-f]{8}[0-9a-f-]{0,28}$' THEN
      RAISE EXCEPTION 'RECUSADO: -v denuncia e o codigo de 8 letras e numeros que aparece na lista'; END IF;
    SELECT count(*) INTO v_n FROM social_reports WHERE starts_with(id::text, current_setting('limiar.denuncia'));
    IF v_n = 0 THEN RAISE EXCEPTION 'RECUSADO: nao ha denuncia com o codigo %', current_setting('limiar.denuncia'); END IF;
    IF v_n > 1 THEN RAISE EXCEPTION 'RECUSADO: ha mais de uma denuncia com esse comeco; copie o codigo inteiro da lista'; END IF;
  END IF;
END
$conferir$;

\if :pediu
SELECT COALESCE((SELECT subject FROM social_reports WHERE :'denuncia' <> '' AND starts_with(id::text, current_setting('limiar.denuncia'))),
                NULLIF(current_setting('limiar.conta'), '')::uuid) AS alvo \gset

\echo '== A conta =='
\x on
SELECT id AS conta, nickname AS nick_atual, previous_nickname AS nick_anterior,
       CASE status WHEN 'active' THEN 'ativa' WHEN 'banned' THEN 'suspensa do jogo' WHEN 'deleting' THEN 'saindo' ELSE 'excluida' END AS situacao,
       CASE WHEN social_suspended_until = 'infinity' THEN 'suspenso sem prazo'
            WHEN social_suspended_until > now() THEN 'suspenso ate ' || to_char(social_suspended_until, 'DD/MM/YYYY HH24:MI') ELSE 'normal' END AS social,
       CASE WHEN nickname_locked_until > now() THEN 'travado ate ' || to_char(nickname_locked_until, 'DD/MM/YYYY HH24:MI') ELSE 'livre' END AS troca_de_nick
FROM users WHERE id = :'alvo'::uuid;
\x off

\echo '== Denuncias contra ela =='
SELECT CASE WHEN EXISTS (SELECT 1 FROM social_reports x WHERE x.id <> r.id AND left(x.id::text, 8) = left(r.id::text, 8))
            THEN r.id::text ELSE left(r.id::text, 8) END AS denuncia,
       to_char(r.created_at, 'DD/MM/YYYY HH24:MI') AS recebida,
       CASE r.reason WHEN 'offensive_name' THEN 'nome ofensivo' WHEN 'harassment' THEN 'assedio' ELSE 'outro' END AS motivo,
       r.nickname AS nick_na_hora, r.previous_nickname AS nick_anterior,
       CASE WHEN EXISTS (SELECT 1 FROM social_reports_open o WHERE o.id = r.id) THEN 'ABERTA' ELSE 'decidida' END AS estado
FROM social_reports r WHERE r.subject = :'alvo'::uuid ORDER BY r.created_at, r.id;

\echo '== Decisoes =='
SELECT m.id AS numero, to_char(m.created_at, 'DD/MM/YYYY HH24:MI') AS quando, left(m.report_id::text, 8) AS denuncia,
       CASE m.action WHEN 'no_action' THEN 'sem-acao' WHEN 'erase_nickname' THEN 'apagar-nick' WHEN 'suspend_social' THEN 'suspender-social'
                     ELSE 'desfez a ' || m.undoes END AS decisao,
       CASE WHEN m.until = 'infinity' THEN 'sem prazo' ELSE to_char(m.until, 'DD/MM/YYYY HH24:MI') END AS vale_ate,
       CASE WHEN m.action <> 'undo' THEN CASE WHEN EXISTS (SELECT 1 FROM social_moderation_active a WHERE a.id = m.id)
         THEN 'nao' ELSE 'sim' END END AS desfeita,
       m.operator AS revisor, m.reason AS motivo
FROM social_moderation m WHERE m.subject = :'alvo'::uuid ORDER BY m.id;
\else

\echo '== Denuncias abertas (hora de Brasilia) =='
SELECT count(*) AS abertas, count(*) FILTER (WHERE created_at < now() - interval '2 days') AS com_prazo_vencido FROM social_reports_open;
\x on
SELECT CASE WHEN EXISTS (SELECT 1 FROM social_reports x WHERE x.id <> r.id AND left(x.id::text, 8) = left(r.id::text, 8))
            THEN r.id::text ELSE left(r.id::text, 8) END AS denuncia,
       CASE WHEN h.horas < 48 THEN 'no prazo: faltam ' || 48 - h.horas || ' h' ELSE 'VENCIDO ha ' || h.horas - 48 || ' h' END AS prazo,
       h.horas / 24 || ' dia(s) e ' || h.horas % 24 || ' h' AS aberta_ha,
       CASE r.reason WHEN 'offensive_name' THEN 'nome ofensivo' WHEN 'harassment' THEN 'assedio' ELSE 'outro' END AS motivo,
       r.nickname AS nick_denunciado, r.previous_nickname AS nick_anterior, u.nickname AS nick_agora,
       (SELECT count(*) || ' denuncia(s), de ' || count(DISTINCT x.reporter) || ' pessoa(s)'
               || CASE WHEN count(*) > count(x.reporter) THEN ' + ' || count(*) - count(x.reporter) || ' de conta ja excluida' ELSE '' END
          FROM social_reports x WHERE x.subject = r.subject) AS contra_a_conta,
       CASE u.status WHEN 'active' THEN 'ativa' WHEN 'banned' THEN 'suspensa do jogo' WHEN 'deleting' THEN 'saindo' ELSE 'excluida' END
         || CASE WHEN u.social_suspended_until = 'infinity' THEN '; social suspenso sem prazo'
                 WHEN u.social_suspended_until > now() THEN '; social suspenso ate ' || to_char(u.social_suspended_until, 'DD/MM/YYYY HH24:MI') ELSE '' END
         || CASE WHEN u.nickname_locked_until > now() THEN '; nick travado ate ' || to_char(u.nickname_locked_until, 'DD/MM/YYYY HH24:MI') ELSE '' END
         AS situacao
FROM social_reports_open r LEFT JOIN users u ON u.id = r.subject
CROSS JOIN LATERAL (SELECT floor(extract(epoch FROM now() - r.created_at) / 3600)::integer AS horas) h
ORDER BY r.created_at, r.id;
\x off
\endif
COMMIT;
