-- Fila de revisão do anti-abuso (P-156; docs/04 A5). SÓ LEITURA. Roteiro: docs/release/ajuste-manual-de-fichas.md §9.
--
--   sem parâmetro      a fila: flags sem decisão, ou com a última decisão "acompanhar"; primeiro a prova que vence antes
--   -v flag=<id>       abre uma flag: detalhe, contas envolvidas, mãos que ainda existem e decisões
--
-- A decisão é outra linha de security_flags (kind = 'flag_review', details.flag_id), gravada por fila-anti-abuso-decidir.sql.
-- Prova: as mãos saem do hand_history 30 dias depois de terminarem (03 §5). Papel: limiar_app.
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?flag} \else \set flag '' \endif
SELECT :'flag' <> '' AS uma_flag \gset

BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
\if :uma_flag

\echo '== F1 · a flag =='
SELECT id, kind AS tipo, user_id AS conta, created_at, jsonb_pretty(details) AS detalhe
FROM security_flags WHERE id = :'flag'::bigint AND kind NOT IN ('flag_review', 'manual_adjust', 'purchase_admin');

\echo '== F2 · contas envolvidas =='
WITH f AS (SELECT * FROM security_flags WHERE id = :'flag'::bigint AND kind NOT IN ('flag_review', 'manual_adjust', 'purchase_admin')
), contas AS (
  SELECT user_id::text AS conta FROM f
  UNION SELECT details->>'from' FROM f UNION SELECT details->>'to' FROM f UNION SELECT details->>'callbackUserId' FROM f
  UNION SELECT jsonb_array_elements_text(details->'pair') FROM f WHERE jsonb_typeof(details->'pair') = 'array'
  UNION SELECT jsonb_array_elements_text(details->'accounts') FROM f WHERE jsonb_typeof(details->'accounts') = 'array'
)
SELECT u.id AS conta, u.display_name AS nome, u.status, u.created_at AS criada, u.last_seen_at AS vista, w.balance AS saldo,
       (SELECT count(*) FROM security_flags x WHERE x.user_id = u.id AND x.kind NOT IN ('flag_review', 'manual_adjust', 'purchase_admin')) AS flags_da_conta
FROM contas c JOIN users u ON u.id::text = c.conta LEFT JOIN wallets w ON w.user_id = u.id ORDER BY u.created_at;

\echo '== F3 · maos citadas que ainda existem (copie as que importam antes de apaga_em) =='
WITH f AS (SELECT CASE WHEN jsonb_typeof(details->'sample') = 'array' THEN details->'sample'
                       WHEN jsonb_typeof(details->'hands') = 'array' THEN details->'hands' ELSE '[]'::jsonb END AS maos
             FROM security_flags WHERE id = :'flag'::bigint)
SELECT h.hand_id, h.table_id AS mesa, h.hand_number AS mao, h.ended_at, h.ended_at + interval '30 days' AS apaga_em
FROM f, jsonb_array_elements_text(f.maos) m JOIN hand_history h ON h.hand_id::text = m ORDER BY h.ended_at;

\echo '== F4 · decisoes ja gravadas =='
SELECT id, created_at, details->>'decisao' AS decisao, to_jsonb(details->>'revisor') AS revisor, to_jsonb(details->>'motivo') AS motivo
FROM security_flags WHERE kind = 'flag_review' AND details->>'flag_id' = :'flag' ORDER BY id;

\else

\echo '== F0 · fila de revisao =='
SELECT f.id AS flag, f.kind AS tipo, f.user_id AS conta, f.created_at,
       CASE f.kind WHEN 'chip_dump_suspect' THEN f.created_at + interval '29 days'
                   WHEN 'soft_play_suspect' THEN f.created_at + interval '29 days'
                   WHEN 'purchase_transfer_suspect' THEN f.created_at + interval '23 days'
                   WHEN 'afk_farm' THEN f.created_at + interval '23 days' END AS prova_ate,
       r.details->>'decisao' AS ultima_decisao
FROM security_flags f
LEFT JOIN LATERAL (SELECT x.details FROM security_flags x WHERE x.kind = 'flag_review' AND x.details->>'flag_id' = f.id::text
                   ORDER BY x.id DESC LIMIT 1) r ON true
WHERE f.kind NOT IN ('flag_review', 'manual_adjust', 'purchase_admin') AND COALESCE(r.details->>'decisao', 'acompanhar') = 'acompanhar'
ORDER BY prova_ate NULLS LAST, f.id;

\endif
COMMIT;
