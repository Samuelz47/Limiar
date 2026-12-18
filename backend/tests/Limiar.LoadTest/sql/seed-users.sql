-- Usuários do teste de carga (M4-T14). Rodar como superusuário (docker compose exec -T postgres psql -U postgres -d limiar)
-- com -v n=1000 -v balance=100000. Cada um ganha a carteira por um lançamento admin_adjust no chip_ledger (03 §5): a
-- conservação (conservation.sql) soma esse lançamento como entrada de fichas. Idempotente pela chave loadtest:seed:<id>.
-- Saída: os uuids, um por linha (o --users-file do Limiar.LoadTest).
\set ON_ERROR_STOP on
BEGIN;
INSERT INTO users (display_name, device_hash)
SELECT 'load-' || lpad(g::text, 5, '0'), sha256(convert_to('loadtest-device-' || g, 'UTF8'))
  FROM generate_series(1, :n) g
 WHERE NOT EXISTS (SELECT 1 FROM users u WHERE u.display_name = 'load-' || lpad(g::text, 5, '0'));
INSERT INTO wallets (user_id, balance)
SELECT u.id, :balance FROM users u
 WHERE u.display_name LIKE 'load-%' AND NOT EXISTS (SELECT 1 FROM wallets w WHERE w.user_id = u.id);
INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
SELECT u.id, :balance, :balance, 'admin_adjust', 'loadtest', 'loadtest:seed:' || u.id FROM users u
 WHERE u.display_name LIKE 'load-%'
   AND NOT EXISTS (SELECT 1 FROM chip_ledger l WHERE l.idempotency_key = 'loadtest:seed:' || u.id);
COMMIT;
\pset tuples_only on
\pset format unaligned
SELECT id FROM users WHERE display_name LIKE 'load-%' ORDER BY display_name LIMIT :n;
