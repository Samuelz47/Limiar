-- Privilégios do limiar_app (M4-T15, P-86, SEC-M4L-05). Roda como limiar_owner, no banco `limiar`, DEPOIS das migrações,
-- e é idempotente: o migrador (migrate/) roda este arquivo a cada deploy. Começa do zero (REVOKE ALL) e concede
-- exatamente o que o código faz hoje; tabela nova nasce SEM acesso para a api até alguém conceder aqui, com a task.
-- O teste DbRolesTests confere a matriz abaixo contra o banco migrado e falha se surgir tabela sem decisão.
--
-- Quem escreve onde (grep dos SQL em Limiar.Persistence e Limiar.Server/Persistence):
--   ledgers (chip_ledger, house_ledger): só INSERT/SELECT. Nada de UPDATE/DELETE/TRUNCATE (o trigger append-only
--   ainda barra, mas agora a api nem tem o privilégio, e não é dona para desligar o trigger).

REVOKE ALL ON ALL TABLES IN SCHEMA public FROM limiar_app;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM limiar_app;

-- Auth guest (AuthStore, M4-T3)
GRANT SELECT, INSERT ON users TO limiar_app;
GRANT UPDATE (last_seen_at) ON users TO limiar_app;
GRANT SELECT, INSERT ON auth_identities TO limiar_app;
GRANT SELECT, INSERT ON refresh_tokens TO limiar_app;
-- Rotação com motivo e sucessor (janela de tolerância do reuso, D-053/D-057, M4-T25).
GRANT UPDATE (revoked_at, revoked_reason, replaced_by) ON refresh_tokens TO limiar_app;

-- Carteira, escrow, banca e ledger (LedgerService, M4-T2; RewardsStore, M4-T5)
GRANT SELECT, INSERT ON wallets TO limiar_app;
GRANT UPDATE (balance, updated_at) ON wallets TO limiar_app;
GRANT SELECT, INSERT ON chip_ledger TO limiar_app;
GRANT SELECT, INSERT ON house_ledger TO limiar_app;
GRANT SELECT, INSERT ON house_accounts TO limiar_app;
GRANT UPDATE (balance) ON house_accounts TO limiar_app;
GRANT SELECT, INSERT, DELETE ON table_escrow TO limiar_app;
GRANT UPDATE (stack, hand_number, updated_at) ON table_escrow TO limiar_app;
GRANT SELECT, INSERT ON wallet_operations TO limiar_app;
GRANT UPDATE (outcome, balance_after, updated_at) ON wallet_operations TO limiar_app;
GRANT SELECT, INSERT ON daily_rewards_log TO limiar_app;

-- Histórico de mãos (PersistenceWorker, M4-T2). DELETE só para a retenção de 30 dias (HandHistoryRetentionService, P-80);
-- sem UPDATE: mão gravada não se edita.
GRANT SELECT, INSERT, DELETE ON hand_history TO limiar_app;

-- Loja (PgShopStore, M4-T9, P-99): catálogo só leitura (o seed vem da migração ShopSeed, como dono); posse só INSERT
-- (nunca revende nem remove); equipado: INSERT no cadastro e UPDATE só das três colunas de item.
GRANT SELECT ON cosmetics TO limiar_app;
GRANT SELECT, INSERT ON user_cosmetics TO limiar_app;
GRANT SELECT, INSERT ON user_equipped TO limiar_app;
GRANT UPDATE (table_theme_id, card_back_id, avatar_id) ON user_equipped TO limiar_app;

-- Rewarded Ads (PgAdsStore, M4-T7, P-99): a sessão nasce no POST /api/ads/session e o crédito do SSV só marca used_at
-- (o slot, o dono e o vencimento nunca mudam; nada é apagado). O crédito usa wallets, chip_ledger e daily_rewards_log (acima).
GRANT SELECT, INSERT ON ad_sessions TO limiar_app;
GRANT UPDATE (used_at) ON ad_sessions TO limiar_app;

-- Jobs de 04 A5 (SecurityJobsService, M4-T13, P-99): a api grava flags e lê as que já existem (deduplicação por
-- kind + details.subject). Só SELECT/INSERT: flag não se edita nem se apaga pela api (a revisão manual é fora dela), e
-- nenhum job bane (users.status segue sem UPDATE). Os jobs leem hand_history, users e chip_ledger (concedidos acima).
GRANT SELECT, INSERT ON security_flags TO limiar_app;

-- Sem acesso da api (nenhum código usa): __EFMigrationsHistory (a api não migra). Tabela nova: quem criar o código concede aqui.

-- Trava de instância única (InstanceLock, SEC-M4L-03, M4-T25): pg_try_advisory_lock de sessão, sem privilégio de tabela.
-- Conferência do id de mesa (SEC-M4L-02): só SELECT em table_escrow, wallet_operations, chip_ledger e house_ledger (acima).

-- Colunas serial (chip_ledger.id, house_ledger.id, …): o INSERT usa nextval da sequência.
GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO limiar_app;
