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
GRANT UPDATE (last_seen_at, nickname, nickname_next_change_at, previous_nickname, previous_nickname_until, rules_accepted_at) ON users TO limiar_app;

-- Social (03 §3.10). Só a exclusão e a limpeza do dono podem editar/apagar denúncias.
GRANT SELECT, INSERT, UPDATE (expires_at, refused) ON social_history TO limiar_app;
GRANT SELECT, INSERT, UPDATE (code) ON friend_codes TO limiar_app;
GRANT SELECT, INSERT, DELETE, UPDATE (hidden, rotated) ON friend_requests TO limiar_app;
GRANT SELECT, INSERT, DELETE ON friendships, user_blocks TO limiar_app;
GRANT INSERT, SELECT (reporter, subject, created_at) ON social_reports TO limiar_app;
-- Sala de espera, convite e push (03 §3.11.4, S1-T12). Encontro e convite só saem pela limpeza e pela exclusão: os limites e o direito
-- de denunciar dependem deles.
GRANT SELECT, INSERT, UPDATE (expires_at) ON room_encounters TO limiar_app;
GRANT SELECT, INSERT, UPDATE (outcome, closed_at) ON room_invites TO limiar_app;
GRANT SELECT, INSERT, UPDATE (since, rooms, links) ON room_quotas TO limiar_app;
GRANT SELECT, INSERT, DELETE ON social_mutes TO limiar_app;
GRANT SELECT, INSERT, UPDATE (invites_enabled, show_nickname) ON push_preferences TO limiar_app;
GRANT SELECT, INSERT, DELETE, UPDATE (user_id, platform, environment, device_hash, last_used_at) ON push_devices TO limiar_app;
-- Partida privada (03 §3.12.8, S1-T7b): registro de 180 dias. A api não apaga; só a limpeza do limiar_owner remove.
GRANT SELECT, INSERT ON private_table_entries TO limiar_app;
GRANT SELECT, INSERT ON private_pair_daily TO limiar_app;
GRANT UPDATE (hands, flow_low_to_high, flow_high_to_low, updated_at) ON private_pair_daily TO limiar_app;
GRANT SELECT, INSERT ON private_bot_daily TO limiar_app;
GRANT UPDATE (hands, net_vs_bots, updated_at) ON private_bot_daily TO limiar_app;
GRANT SELECT, INSERT ON auth_identities TO limiar_app;
GRANT SELECT, INSERT ON refresh_tokens TO limiar_app;
-- Bônus já usado por aparelho ou perfil de loja (M4-T33, 03 §5.1): a api marca e tira a data de vencimento quando a marca volta a
-- ser usada. Não apaga marca nem mexe em `blocked`.
GRANT SELECT, INSERT (subject_hash) ON signup_marks TO limiar_app;
GRANT UPDATE (release_on) ON signup_marks TO limiar_app;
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

-- Compra de fichas (M4-T39, docs/03 §5.2): conta, SKU, fichas, loja e aparelho não mudam, e a api não apaga compra
GRANT SELECT, INSERT ON purchase_intents TO limiar_app;
GRANT SELECT, INSERT ON purchases TO limiar_app;
GRANT UPDATE (store_transaction_id, purchase_token, token_hash, price_micros, currency, country, state, reject_reason, refund_via,
  refund_count, refund_debited, debt, refund_strike, partial_refund, store_checked_at, purchased_at, pending_seen_at, credited_at,
  consumed_at, refund_requested_at, refunded_at, store_refunded_at, released_at, alerts_due, alerts_sent,
  presented_by, presented_at, presented_by_others, swap_debt) ON purchases TO limiar_app;
GRANT SELECT ON purchase_settings TO limiar_app;
GRANT UPDATE (sales_enabled, sandbox_until, updated_at) ON purchase_settings TO limiar_app;

-- Exclusão de conta e limpeza diária (M4-T33, 03 §5.1): a api não ganha DELETE nas tabelas da conta nem UPDATE de users.status. Só
-- executa estas funções SECURITY DEFINER do limiar_owner, que conferem o estado da conta e têm os prazos dentro. O REVOKE do PUBLIC
-- vai aqui também porque a restauração do backup é sem ACL. limiar_mark_deleting é interna: ninguém de fora a chama.
REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA public FROM PUBLIC, limiar_app;
GRANT EXECUTE ON FUNCTION limiar_request_deletion(uuid, text, interval, boolean) TO limiar_app;
GRANT EXECUTE ON FUNCTION limiar_cancel_deletion(uuid) TO limiar_app;
GRANT EXECUTE ON FUNCTION limiar_expire_deletion_wait(uuid) TO limiar_app;
GRANT EXECUTE ON FUNCTION limiar_finalize_deletion(uuid) TO limiar_app;
GRANT EXECUTE ON FUNCTION limiar_purge_personal_data(integer) TO limiar_app;
GRANT EXECUTE ON FUNCTION limiar_purge_purchases(integer) TO limiar_app;
GRANT EXECUTE ON FUNCTION limiar_settle_chip_debt(uuid, text) TO limiar_app;
-- Compra em dúvida (P-659, 03 §5.2): põe a conta numa recusa da Apple sem dar UPDATE de user_id à api.
GRANT EXECUTE ON FUNCTION limiar_credit_doubtful_purchase(bigint, uuid, timestamptz) TO limiar_app;
-- Crédito manual na conta errada (P-662, D-255): idem, troca a conta só do que o PO creditou. A api só desce o swap_debt (trigger).
GRANT EXECUTE ON FUNCTION limiar_swap_manual_credit(bigint, uuid, uuid, bigint, timestamptz) TO limiar_app;

-- Trava de restauração (P-572, 03 §5.3): a api lê a marca e bate pela função, que recusa se o banco voltou no tempo. Sem UPDATE: ela
-- não abre a própria trava. restore_releases é só do limiar_owner (infra/backup/release-restore-hold.sh).
GRANT SELECT ON server_heartbeat TO limiar_app;
GRANT EXECUTE ON FUNCTION limiar_restore_hold() TO limiar_app;
GRANT EXECUTE ON FUNCTION limiar_heartbeat() TO limiar_app;

-- Moderação (03 §3.10.10): a api só consulta a recusa de um nick. O registro, as visões e a limpeza ficam com o limiar_owner.
-- Uma restauração pode trazer um backup anterior à migração ModerationDeadlines.
SELECT to_regprocedure('public.limiar_nickname_was_erased(uuid,text)') IS NOT NULL AS has_erased_nickname \gset
\if :has_erased_nickname
GRANT EXECUTE ON FUNCTION public.limiar_nickname_was_erased(uuid, text) TO limiar_app;
\endif

-- A api não acessa __EFMigrationsHistory: quem migra é o limiar_owner.

-- Trava de instância única (InstanceLock, SEC-M4L-03, M4-T25): pg_try_advisory_lock de sessão, sem privilégio de tabela.
-- Conferência do id de mesa (SEC-M4L-02): só SELECT em table_escrow, wallet_operations, chip_ledger e house_ledger (acima).

-- Colunas serial (chip_ledger.id, house_ledger.id, …): o INSERT usa nextval da sequência.
GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO limiar_app;
