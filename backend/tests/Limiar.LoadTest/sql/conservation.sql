-- Conservação de fichas no banco (04 B4 "INV-02 verificada via banco"; LED-05; P-103). Só leitura; um SELECT só, então
-- todas as somas saem do mesmo snapshot. Saída: chave=valor, uma por linha.
--   system    = Σ carteiras + Σ escrow + Σ bancas
--   external  = entradas e saídas de fichas do sistema pelo chip_ledger: signup_grant, admin_adjust comum, daily_login,
--               ad_reward (faucets), shop_purchase (sink, delta negativo), account_deleted (saldo perdido na exclusão) e a
--               compra com dinheiro (chip_purchase, purchase_refund, purchase_refund_reversed). Mesa (buyin/cashout/crash_refund) é
--               movimento interno e fica de fora; a banca só tem lançamentos internos (bot_*, crash_refund).
--               O admin_adjust de mesa (ref_id com operação em wallet_operations) não é ficha nova: fica de fora, como no
--               quadro D9 de docs/qa/ajuste-manual-diagnostico.sql (e na A1 de docs/qa/economy-queries.sql).
--   ok        = system = external, toda carteira = Σ do seu ledger, toda banca = Σ do seu house_ledger, nada negativo
\set ON_ERROR_STOP on
\pset tuples_only on
\pset format unaligned
WITH s AS (
  SELECT
    (SELECT COALESCE(SUM(balance), 0) FROM wallets)::bigint AS wallets,
    (SELECT COALESCE(SUM(stack), 0) FROM table_escrow)::bigint AS escrow,
    (SELECT count(*) FROM table_escrow)::bigint AS escrow_rows,
    (SELECT COALESCE(SUM(balance), 0) FROM house_accounts)::bigint AS house,
    (SELECT COALESCE(SUM(delta), 0) FROM chip_ledger l
      WHERE reason IN ('signup_grant', 'daily_login', 'ad_reward', 'shop_purchase', 'account_deleted',
                       'chip_purchase', 'purchase_refund', 'purchase_refund_reversed')
         OR (reason = 'admin_adjust'
             AND NOT EXISTS (SELECT 1 FROM wallet_operations o WHERE o.table_id = l.ref_id)))::bigint AS external,
    (SELECT count(*) FROM wallets w
      WHERE w.balance <> COALESCE((SELECT SUM(delta) FROM chip_ledger l WHERE l.user_id = w.user_id), 0))::bigint AS wallet_mismatch,
    (SELECT count(*) FROM house_accounts h
      WHERE h.balance <> COALESCE((SELECT SUM(delta) FROM house_ledger l WHERE l.tier = h.tier), 0))::bigint AS house_mismatch,
    (SELECT count(*) FROM wallets WHERE balance < 0)::bigint AS negative_wallets,
    (SELECT count(*) FROM wallet_operations WHERE kind = 'crash')::bigint AS crash_ops,
    (SELECT COALESCE(SUM(delta), 0) FROM chip_ledger WHERE reason = 'crash_refund')::bigint AS crash_refund_users,
    (SELECT COALESCE(SUM(delta), 0) FROM house_ledger WHERE reason = 'crash_refund')::bigint AS crash_refund_house,
    (SELECT count(*) FROM hand_history)::bigint AS hands
)
SELECT 'wallets=' || wallets || E'\nescrow=' || escrow || E'\nescrow_rows=' || escrow_rows || E'\nhouse=' || house
    || E'\nsystem=' || (wallets + escrow + house) || E'\nexternal=' || external
    || E'\nwallet_mismatch=' || wallet_mismatch || E'\nhouse_mismatch=' || house_mismatch
    || E'\nnegative_wallets=' || negative_wallets || E'\ncrash_ops=' || crash_ops
    || E'\ncrash_refund_users=' || crash_refund_users || E'\ncrash_refund_house=' || crash_refund_house
    || E'\nhands=' || hands
    || E'\nok=' || ((wallets + escrow + house) = external AND wallet_mismatch = 0 AND house_mismatch = 0 AND negative_wallets = 0)
  FROM s;
