-- Situação de UMA conta, antes e depois de suspender ou reativar (P-509). SÓ LEITURA.
-- Roteiro: docs/release/ajuste-manual-de-fichas.md §11. Papel: limiar_app.
--
--   -v conta=<uuid>
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?conta} \else \set conta '' \endif

BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;

\echo '== S1 · a conta =='
SELECT u.id AS conta, u.display_name AS nome, u.status, u.created_at AS criada, u.last_seen_at AS vista,
       w.balance AS saldo, (SELECT e.stack FROM table_escrow e WHERE e.user_id = u.id) AS em_mesa,
       w.balance = COALESCE((SELECT sum(l.delta) FROM chip_ledger l WHERE l.user_id = u.id), 0) AS carteira_ok,
       (SELECT count(*) FROM refresh_tokens t WHERE t.user_id = u.id AND t.revoked_at IS NULL AND t.expires_at > now()) AS chaves_validas,
       -- A recusa do refresh de conta suspensa atualiza last_seen_at: a última vez que o app dela recebeu o aviso.
       (SELECT u.last_seen_at WHERE u.status = 'banned' AND u.last_seen_at > (SELECT max(f.created_at) FROM security_flags f
          WHERE f.kind = 'flag_review' AND f.details->>'acao' = 'suspender' AND f.details->>'conta' = u.id::text)) AS viu_o_aviso_em
FROM users u LEFT JOIN wallets w ON w.user_id = u.id WHERE u.id = :'conta'::uuid;

\echo '== S2 · outras contas do mesmo aparelho ou da mesma rede (ate 20) =='
SELECT o.id AS conta, o.display_name AS nome, o.status, o.created_at AS criada,
       COALESCE(o.device_hash = u.device_hash, false) AS mesmo_aparelho, COALESCE(o.signup_net_hash = u.signup_net_hash, false) AS mesma_rede
FROM users u JOIN users o ON o.id <> u.id AND (o.device_hash = u.device_hash OR o.signup_net_hash = u.signup_net_hash)
WHERE u.id = :'conta'::uuid ORDER BY 5 DESC, o.created_at DESC LIMIT 20;

\echo '== S3 · flags que citam a conta =='
SELECT f.id AS flag, f.kind AS tipo, f.created_at,
       (SELECT r.details->>'decisao' FROM security_flags r WHERE r.kind = 'flag_review' AND r.details->>'flag_id' = f.id::text
        ORDER BY r.id DESC LIMIT 1) AS ultima_decisao
FROM security_flags f
WHERE f.kind NOT IN ('flag_review', 'manual_adjust', 'purchase_admin')
  AND (f.user_id = :'conta'::uuid OR f.details->>'from' = lower(:'conta') OR f.details->>'to' = lower(:'conta')
       OR f.details->'pair' ? lower(:'conta') OR f.details->'accounts' ? lower(:'conta'))
ORDER BY f.id;

\echo '== S4 · suspensoes e reativacoes desta conta =='
SELECT id, created_at, details->>'acao' AS acao, details->>'flag_id' AS flag, to_jsonb(details->>'revisor') AS revisor,
       to_jsonb(details->>'motivo') AS motivo
FROM security_flags WHERE kind = 'flag_review' AND details->>'conta' = lower(:'conta') ORDER BY id;
COMMIT;
