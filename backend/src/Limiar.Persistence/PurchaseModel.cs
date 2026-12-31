namespace Limiar.Persistence;

/// <summary>
/// Tabelas, trigger e funções da compra de fichas (03 §5.2, M4-T39, D-208). SQL à mão: o EF não modela a compra; quem a lê e grava é
/// o <see cref="PgPurchaseStore"/>.
/// </summary>
internal static class PurchaseModel
{
    private const string Tables = """
        CREATE TABLE purchase_intents (
          id           uuid PRIMARY KEY DEFAULT gen_random_uuid(),
          user_id      uuid NOT NULL REFERENCES users(id),
          store        varchar(6)  NOT NULL CHECK (store IN ('google','apple')),
          sku          varchar(40) NOT NULL,
          device_mark  bytea NOT NULL CHECK (octet_length(device_mark) = 32),
          created_at   timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_purchase_intents_user   ON purchase_intents (user_id, created_at);
        CREATE INDEX ix_purchase_intents_device ON purchase_intents (device_mark, created_at);

        CREATE TABLE purchases (
          id                   bigserial PRIMARY KEY,
          user_id              uuid REFERENCES users(id),
          intent_id            uuid, -- sem FK de propósito: ON DELETE atualizaria compras fora da ordem de id (SEC-R244-04)
          store                varchar(6) NOT NULL CHECK (store IN ('google','apple')),
          store_transaction_id varchar(64),
          purchase_token       text,
          token_hash           bytea,
          sku                  varchar(40) NOT NULL,
          chips                bigint NOT NULL CHECK (chips > 0),
          price_micros         bigint,
          currency             char(3),
          country              varchar(3),
          is_test              boolean NOT NULL DEFAULT false,
          state                varchar(10) NOT NULL,
          reject_reason        varchar(12),
          refund_via           varchar(8),
          refund_count         integer NOT NULL DEFAULT 0,
          refund_debited       bigint  NOT NULL DEFAULT 0 CHECK (refund_debited >= 0),
          debt                 bigint  NOT NULL DEFAULT 0 CHECK (debt >= 0),
          refund_strike        boolean NOT NULL DEFAULT false,
          partial_refund       integer,
          device_mark          bytea,
          device_release_on    date,
          store_checked_at     timestamptz NOT NULL,
          created_at           timestamptz NOT NULL DEFAULT now(),
          purchased_at         timestamptz,
          pending_seen_at      timestamptz,
          credited_at          timestamptz,
          consumed_at          timestamptz,
          refund_requested_at  timestamptz,
          refunded_at          timestamptz,
          store_refunded_at    timestamptz,
          alerts_due           integer NOT NULL DEFAULT 0,
          alerts_sent          integer NOT NULL DEFAULT 0,
          CONSTRAINT ux_purchases_transaction UNIQUE (store, store_transaction_id),
          CONSTRAINT ux_purchases_token UNIQUE (store, token_hash),
          CONSTRAINT ck_purchases_state CHECK (state IN ('pending','canceled','credited','voided','refunding','refunded','rejected')),
          CONSTRAINT ck_purchases_transaction CHECK (store_transaction_id IS NOT NULL OR state IN ('pending','canceled','rejected')),
          CONSTRAINT ck_purchases_reject CHECK ((state = 'rejected') = (reject_reason IS NOT NULL)),
          CONSTRAINT ck_purchases_via CHECK ((state = 'refunded') = (refund_via IS NOT NULL) AND refund_via IN ('store','external')),
          CONSTRAINT ck_purchases_credited CHECK (state NOT IN ('credited','refunding') OR credited_at IS NOT NULL),
          CONSTRAINT ck_purchases_orphan_debt CHECK (user_id IS NOT NULL OR debt = 0),
          CONSTRAINT ck_purchases_refund_sum CHECK (user_id IS NULL
            OR refund_debited + debt = CASE WHEN state IN ('refunding','refunded') THEN chips ELSE 0 END)
        );
        CREATE INDEX ix_purchases_user   ON purchases (user_id, id);
        CREATE INDEX ix_purchases_intent ON purchases (intent_id) WHERE intent_id IS NOT NULL;
        CREATE UNIQUE INDEX ux_purchases_google_intent ON purchases (intent_id) WHERE store = 'google' AND credited_at IS NOT NULL;
        CREATE INDEX ix_purchases_device ON purchases (device_mark) WHERE device_mark IS NOT NULL;
        CREATE INDEX ix_purchases_debt   ON purchases (user_id, id) WHERE debt > 0;
        CREATE INDEX ix_purchases_work   ON purchases (state, id) WHERE state IN ('pending','refunding')
          OR (store = 'google' AND state = 'credited' AND consumed_at IS NULL);
        CREATE INDEX ix_purchases_alerts ON purchases (id) WHERE alerts_due <> alerts_sent;
        CREATE INDEX ix_purchases_credited ON purchases (credited_at) WHERE credited_at IS NOT NULL;

        CREATE TABLE purchase_settings (
          id             boolean PRIMARY KEY DEFAULT true CHECK (id),
          sales_enabled  boolean NOT NULL DEFAULT true,
          sandbox_until  timestamptz,
          updated_at     timestamptz NOT NULL DEFAULT now(),
          CONSTRAINT ck_purchase_settings_sandbox CHECK (sandbox_until <= updated_at + interval '14 days')
        );
        INSERT INTO purchase_settings DEFAULT VALUES;
        """;

    private const string Guard = """
        -- O que a compra é não muda depois de gravado; a conta só sai (exclusão) e o número da loja só chega (pendente).
        CREATE FUNCTION limiar_purchases_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF (NEW.id, NEW.store, NEW.sku, NEW.chips, NEW.is_test, NEW.created_at) IS DISTINCT FROM (OLD.id, OLD.store, OLD.sku, OLD.chips, OLD.is_test, OLD.created_at)
             OR (OLD.store_transaction_id IS NOT NULL AND NEW.store_transaction_id IS DISTINCT FROM OLD.store_transaction_id)
             OR (OLD.credited_at IS NOT NULL AND NEW.credited_at IS DISTINCT FROM OLD.credited_at)
             OR (NEW.user_id IS NOT NULL AND NEW.user_id IS DISTINCT FROM OLD.user_id)
             OR (NEW.intent_id IS NOT NULL AND NEW.intent_id IS DISTINCT FROM OLD.intent_id)
             OR (NEW.device_mark IS NOT NULL AND NEW.device_mark IS DISTINCT FROM OLD.device_mark) THEN
            RAISE EXCEPTION 'purchases: o que a compra % é não muda', OLD.id USING ERRCODE = 'restrict_violation';
          END IF;
          RETURN NEW;
        END $$;
        """;

    private const string GuardTrigger = """
        CREATE TRIGGER purchases_guard BEFORE UPDATE ON purchases FOR EACH ROW EXECUTE FUNCTION limiar_purchases_guard();
        """;

    /// <summary>
    /// Abate da dívida (03 §3.9.8): todo crédito de usuário a chama na própria transação. Roda com os direitos de quem chama. Fica no
    /// banco para o C# e o <c>ajuste-manual.sql</c> usarem o mesmo código.
    /// </summary>
    private const string Settle = """
        CREATE FUNCTION limiar_settle_chip_debt(p_user uuid, p_credit_key text) RETURNS bigint
          LANGUAGE plpgsql SET search_path = pg_catalog, public, pg_temp AS $$
        DECLARE v_balance bigint; v record; v_pay bigint; v_key text;
        BEGIN
          SELECT balance INTO v_balance FROM wallets WHERE user_id = p_user FOR UPDATE;
          IF NOT FOUND THEN RETURN NULL; END IF;
          FOR v IN SELECT id, debt FROM purchases WHERE user_id = p_user AND debt > 0 ORDER BY id FOR UPDATE LOOP
            EXIT WHEN v_balance = 0;
            v_pay := least(v.debt, v_balance);
            v_balance := v_balance - v_pay;
            v_key := 'debt:' || p_credit_key || ':' || v.id;
            IF length(v_key) > 100 THEN
              v_key := 'debt:h:' || encode(sha256(convert_to(p_credit_key, 'UTF8')), 'hex') || ':' || v.id;
            END IF;
            UPDATE wallets SET balance = v_balance, updated_at = now() WHERE user_id = p_user;
            INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
            VALUES (p_user, -v_pay, v_balance, 'purchase_refund', 'iap:' || v.id, v_key);
            UPDATE purchases SET debt = debt - v_pay, refund_debited = refund_debited + v_pay WHERE id = v.id;
          END LOOP;
          RETURN v_balance;
        END $$;
        """;

    /// <summary>A exclusão da D-177 com a limpeza das compras (03 §3.9.10), na mesma transação e depois da carteira.</summary>
    private const string Finalize = """
        CREATE OR REPLACE FUNCTION limiar_finalize_deletion(p_user uuid) RETURNS text
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        DECLARE v users%ROWTYPE; v_balance bigint; v_release date; v_mark bytea; v_device_mark bytea;
        BEGIN
          SELECT * INTO v FROM users WHERE id = p_user FOR NO KEY UPDATE;
          IF NOT FOUND THEN RETURN 'unknown'; END IF;
          IF v.status = 'deleted' THEN RETURN 'deleted'; END IF;
          IF v.status <> 'deleting' THEN RETURN 'not_deleting'; END IF;
          IF EXISTS (SELECT 1 FROM table_escrow WHERE user_id = p_user) THEN RETURN 'seated'; END IF;

          SELECT balance INTO v_balance FROM wallets WHERE user_id = p_user FOR UPDATE;
          IF v_balance > 0 THEN
            INSERT INTO chip_ledger (user_id, delta, balance_after, reason, idempotency_key)
            VALUES (p_user, -v_balance, 0, 'account_deleted', 'delete:' || p_user);
          END IF;
          DELETE FROM wallets WHERE user_id = p_user;

          -- Compras: fica o registro fiscal sem a conta; a marca do aparelho segura a suspensão por 180 dias do pedido.
          PERFORM 1 FROM purchases WHERE user_id = p_user ORDER BY id FOR UPDATE;
          UPDATE purchases SET user_id = NULL, intent_id = NULL, purchase_token = NULL, token_hash = NULL, country = NULL,
                               partial_refund = NULL, debt = 0,
                               device_release_on = ((v.deletion_requested_at AT TIME ZONE 'UTC') + interval '180 days')::date
           WHERE user_id = p_user AND store_transaction_id IS NOT NULL;
          DELETE FROM purchases WHERE user_id = p_user;
          DELETE FROM purchase_intents WHERE user_id = p_user;

          -- Marcas do bônus: vencem 12 meses depois do pedido (o de uma restauração traz a data original). Travadas uma a uma, na
          -- ordem do hash, e só depois se procura outra conta do aparelho: a 2ª de duas exclusões simultâneas já vê a 1ª.
          v_release := ((v.deletion_requested_at AT TIME ZONE 'UTC') + interval '12 months')::date;
          v_device_mark := sha256(convert_to('limiar:mark:device:', 'UTF8') || v.device_hash);
          FOR v_mark IN
            SELECT m FROM (SELECT v_device_mark AS m UNION
              SELECT sha256(convert_to('limiar:mark:store:' || provider_subject, 'UTF8')) FROM auth_identities
               WHERE user_id = p_user AND provider <> 'guest') s ORDER BY m
          LOOP
            PERFORM 1 FROM signup_marks WHERE subject_hash = v_mark FOR UPDATE;
            IF v_mark <> v_device_mark OR NOT EXISTS (
                 SELECT 1 FROM users WHERE device_hash = v.device_hash AND id <> p_user AND status <> 'deleted') THEN
              UPDATE signup_marks SET release_on = v_release WHERE subject_hash = v_mark;
            END IF;
          END LOOP;

          DELETE FROM auth_identities   WHERE user_id = p_user;
          DELETE FROM refresh_tokens    WHERE user_id = p_user;
          DELETE FROM user_equipped     WHERE user_id = p_user;
          DELETE FROM user_cosmetics    WHERE user_id = p_user;
          DELETE FROM ad_sessions       WHERE user_id = p_user;
          DELETE FROM daily_rewards_log WHERE user_id = p_user;
          -- Os hashes de IP e rede ficam até completar 8 dias do cadastro (limiar_purge_personal_data).
          UPDATE users SET status = 'deleted', deleted_at = now(), display_name = 'Conta excluída', device_hash = NULL,
                           last_seen_at = created_at
           WHERE id = p_user;
          RETURN 'deleted';
        END $$;
        """;

    /// <summary>Prazos da compra (03 §3.8.8), numa função à parte: a <c>limiar_purge_personal_data</c> fica como estava, salvo as flags.</summary>
    private const string Purge = """
        CREATE FUNCTION limiar_purge_purchases(p_batch integer, OUT purchases_gone integer, OUT intents_gone integer, OUT devices_gone integer)
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        BEGIN
          IF p_batch IS NULL OR p_batch NOT BETWEEN 1 AND 10000 THEN
            RAISE EXCEPTION 'limiar_purge_purchases: lote fora de 1 a 10000' USING ERRCODE = 'invalid_parameter_value';
          END IF;
          -- 5 anos contados do 1º dia do ano seguinte ao da compra. Com dívida em aberto, espera quitar.
          DELETE FROM purchases WHERE id = ANY (ARRAY(
            SELECT id FROM purchases
             WHERE date_trunc('year', COALESCE(purchased_at, created_at) AT TIME ZONE 'UTC') + interval '6 years' <= (now() AT TIME ZONE 'UTC')
               AND debt = 0 AND state <> 'refunding' ORDER BY id LIMIT p_batch FOR UPDATE SKIP LOCKED));
          GET DIAGNOSTICS purchases_gone = ROW_COUNT;
          DELETE FROM purchase_intents WHERE id = ANY (ARRAY(
            SELECT id FROM purchase_intents WHERE created_at < now() - interval '4320 hours' LIMIT p_batch FOR UPDATE SKIP LOCKED));
          GET DIAGNOSTICS intents_gone = ROW_COUNT;
          UPDATE purchases SET device_mark = NULL, device_release_on = NULL WHERE id = ANY (ARRAY(
            SELECT id FROM purchases WHERE device_release_on <= (now() AT TIME ZONE 'UTC')::date ORDER BY id LIMIT p_batch FOR UPDATE SKIP LOCKED));
          GET DIAGNOSTICS devices_gone = ROW_COUNT;
        END $$;
        REVOKE EXECUTE ON FUNCTION limiar_purge_purchases(integer) FROM PUBLIC;
        """;

    private const string KeptFlags = "('manual_adjust', 'flag_review')";
    private static string PurgePersonal => AccountModel.Original("limiar_purge_personal_data").Replace("CREATE FUNCTION", "CREATE OR REPLACE FUNCTION");

    internal static string PurchasePurgePersonal => PurgePersonal.Replace(KeptFlags, "('manual_adjust', 'flag_review', 'purchase_admin')");

    public static string Up => string.Join("\n\n", Tables, Guard, GuardTrigger, Settle, Finalize, Purge,
        // As decisões do PO sobre uma compra explicam o ledger: ficam, como o ajuste manual.
        PurchasePurgePersonal);

    public static string Down => string.Join("\n\n",
        PurgePersonal,
        AccountModel.Original("limiar_finalize_deletion").Replace("CREATE FUNCTION", "CREATE OR REPLACE FUNCTION"),
        """
        DROP FUNCTION limiar_purge_purchases(integer);
        DROP FUNCTION limiar_settle_chip_debt(uuid, text);
        DROP TABLE purchase_settings;
        DROP TABLE purchases;
        DROP TABLE purchase_intents;
        DROP FUNCTION limiar_purchases_guard();
        """);

    // ------------------------------------------------------------------ compra em dúvida (P-659, D-218)

    private const string AccountRule = "OR (NEW.user_id IS NOT NULL AND NEW.user_id IS DISTINCT FROM OLD.user_id)";
    private static string ReplaceGuard => Guard.Replace("CREATE FUNCTION", "CREATE OR REPLACE FUNCTION");

    private static string SupportGuard => ReplaceGuard.Replace(AccountRule, """
            OR (NEW.user_id IS NOT NULL AND NEW.user_id IS DISTINCT FROM OLD.user_id AND NOT COALESCE(
                       OLD.user_id IS NULL AND OLD.device_mark IS NULL AND OLD.store = 'apple' AND OLD.state = 'rejected' AND NOT OLD.is_test
                       AND OLD.store_refunded_at IS NULL AND (OLD.reject_reason = 'no_account' OR (OLD.reject_reason = 'not_paid' AND OLD.price_micros > 0))
                       AND NEW.state = 'credited', false))
            """);

    /// <summary>
    /// <c>compra creditar</c> e <c>compra liberar</c> (03 §3.9.9 e §5.2). A conta de uma recusa em dúvida só entra pela função, que o
    /// <c>limiar_app</c> executa sem ganhar <c>UPDATE</c> de <c>user_id</c>; o trigger confere a mesma passagem.
    /// </summary>
    public static string SupportUp => string.Join("\n\n",
        "ALTER TABLE purchases ADD COLUMN released_at timestamptz;",
        SupportGuard,
        """
        CREATE FUNCTION limiar_credit_doubtful_purchase(p_id bigint, p_user uuid, p_now timestamptz) RETURNS boolean
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        BEGIN
          UPDATE purchases SET user_id = p_user, state = 'credited', reject_reason = NULL, credited_at = p_now
           WHERE id = p_id AND p_user IS NOT NULL AND store = 'apple' AND state = 'rejected' AND NOT is_test AND store_refunded_at IS NULL
             AND (user_id = p_user OR (user_id IS NULL AND device_mark IS NULL))
             AND (reject_reason = 'no_account' OR (reject_reason = 'not_paid' AND price_micros > 0));
          RETURN FOUND;
        END $$;
        REVOKE EXECUTE ON FUNCTION limiar_credit_doubtful_purchase(bigint, uuid, timestamptz) FROM PUBLIC;
        """);

    public static string SupportDown => string.Join("\n\n",
        "DROP FUNCTION limiar_credit_doubtful_purchase(bigint, uuid, timestamptz);", ReplaceGuard, "ALTER TABLE purchases DROP COLUMN released_at;");

    // ------------------------------------------------------------------ quem apresentou a compra em dúvida (P-695, D-229)

    private const string DeviceRule = "OR (NEW.device_mark IS NOT NULL AND NEW.device_mark IS DISTINCT FROM OLD.device_mark)";
    private const string LockOwn = "PERFORM 1 FROM purchases WHERE user_id = p_user ORDER BY id FOR UPDATE;";

    /// <summary>
    /// A primeira conta cujo app apresentou a transação, quando, e se outra também apresentou (03 §3.9.9). A linha antiga fica sem nada até o
    /// app reenviar. Gravada, a conta não troca: só sai, na exclusão dela.
    /// </summary>
    public static string PresenterUp => string.Join("\n\n",
        """
        ALTER TABLE purchases
          ADD COLUMN presented_by uuid REFERENCES users(id),
          ADD COLUMN presented_at timestamptz,
          ADD COLUMN presented_by_others boolean NOT NULL DEFAULT false,
          ADD CONSTRAINT ck_purchases_presented CHECK (presented_at IS NOT NULL OR (presented_by IS NULL AND NOT presented_by_others));
        CREATE INDEX ix_purchases_presented ON purchases (presented_by) WHERE presented_by IS NOT NULL;
        """,
        PresenterGuard, PresenterFinalize);

    private static string PresenterGuard => SupportGuard.Replace(DeviceRule, DeviceRule + """

                     OR (OLD.presented_at IS NOT NULL AND (NEW.presented_at IS DISTINCT FROM OLD.presented_at
                         OR (NEW.presented_by IS NOT NULL AND NEW.presented_by IS DISTINCT FROM OLD.presented_by)))
            """);

    private static string PresenterFinalize => Finalize.Replace(LockOwn, """
            PERFORM 1 FROM purchases WHERE user_id = p_user OR presented_by = p_user ORDER BY id FOR UPDATE;
                      UPDATE purchases SET presented_by = NULL WHERE presented_by = p_user;
            """);

    public static string PresenterDown => string.Join("\n\n", Finalize, SupportGuard, """
        ALTER TABLE purchases DROP COLUMN presented_by, DROP COLUMN presented_at, DROP COLUMN presented_by_others;
        """);

    // ------------------------------------------------------------------ troca da conta de um crédito manual (P-662, D-255)

    /// <summary>
    /// A passagem que o trigger e a função aceitam: compra creditada pelo comando. Sem abertura e com conta, só o <c>compra creditar</c> a
    /// põe; a que o app abriu guarda <c>intent_id</c> enquanto tem conta.
    /// </summary>
    private static string SwapGuard
    {
        get
        {
            const string doubt = "AND NEW.state = 'credited', false))";
            var guard = PresenterGuard.Replace(doubt, """
                AND NEW.state = 'credited', false)
                           AND NOT COALESCE(OLD.user_id IS NOT NULL AND OLD.intent_id IS NULL AND OLD.device_mark IS NULL AND OLD.store = 'apple' AND NOT OLD.is_test
                           AND OLD.state = 'credited' AND NEW.state = 'credited' AND OLD.swap_debt = 0
                           AND NEW.swapped_from = OLD.user_id AND NEW.swap_count = OLD.swap_count + 1, false))
                """);
            return guard.Replace(DeviceRule, DeviceRule + """

                         OR (NEW.user_id IS NOT DISTINCT FROM OLD.user_id AND (NEW.swap_count, NEW.swapped_at) IS DISTINCT FROM (OLD.swap_count, OLD.swapped_at))
                         OR (NEW.swap_count = OLD.swap_count AND (NEW.swap_debt > OLD.swap_debt
                             OR (NEW.swapped_from IS NOT NULL AND NEW.swapped_from IS DISTINCT FROM OLD.swapped_from)))
                """);
        }
    }

    /// <summary>O mesmo abate, também sobre a dívida que uma troca deixou. A mesma compra nunca deve das duas formas à mesma conta.</summary>
    private const string SwapSettle = """
        CREATE OR REPLACE FUNCTION limiar_settle_chip_debt(p_user uuid, p_credit_key text) RETURNS bigint
          LANGUAGE plpgsql SET search_path = pg_catalog, public, pg_temp AS $$
        DECLARE v_balance bigint; v record; v_owed bigint; v_pay bigint; v_key text;
        BEGIN
          SELECT balance INTO v_balance FROM wallets WHERE user_id = p_user FOR UPDATE;
          IF NOT FOUND THEN RETURN NULL; END IF;
          FOR v IN SELECT id, debt, swap_debt, COALESCE(user_id = p_user, false) AS own FROM purchases
                    WHERE (user_id = p_user AND debt > 0) OR (swapped_from = p_user AND swap_debt > 0) ORDER BY id FOR UPDATE LOOP
            EXIT WHEN v_balance = 0;
            v_owed := CASE WHEN v.own THEN v.debt ELSE v.swap_debt END;
            v_pay := least(v_owed, v_balance);
            v_balance := v_balance - v_pay;
            v_key := 'debt:' || p_credit_key || ':' || v.id;
            IF length(v_key) > 100 THEN
              v_key := 'debt:h:' || encode(sha256(convert_to(p_credit_key, 'UTF8')), 'hex') || ':' || v.id;
            END IF;
            UPDATE wallets SET balance = v_balance, updated_at = now() WHERE user_id = p_user;
            INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
            VALUES (p_user, -v_pay, v_balance, 'purchase_refund', 'iap:' || v.id, v_key);
            IF v.own THEN
              UPDATE purchases SET debt = debt - v_pay, refund_debited = refund_debited + v_pay WHERE id = v.id;
            ELSE
              UPDATE purchases SET swap_debt = swap_debt - v_pay WHERE id = v.id;
            END IF;
          END LOOP;
          RETURN v_balance;
        END $$;
        """;

    private static string OrReplace(string function) => function.Replace("CREATE FUNCTION", "CREATE OR REPLACE FUNCTION");

    internal static string SwapFinalize => PresenterFinalize.Replace("OR presented_by = p_user ORDER BY id FOR UPDATE;", """
            OR presented_by = p_user OR swapped_from = p_user ORDER BY id FOR UPDATE;
                      UPDATE purchases SET swapped_from = NULL, swap_debt = 0 WHERE swapped_from = p_user;
            """);

    public static string SwapUp => string.Join("\n\n",
        """
        ALTER TABLE purchases
          ADD COLUMN swapped_from uuid REFERENCES users(id),
          ADD COLUMN swapped_at timestamptz,
          ADD COLUMN swap_count integer NOT NULL DEFAULT 0,
          ADD COLUMN swap_debt bigint NOT NULL DEFAULT 0,
          ADD CONSTRAINT ck_purchases_swap CHECK (swap_debt BETWEEN 0 AND chips AND (swap_debt = 0 OR swapped_from IS NOT NULL)
            AND swapped_from IS DISTINCT FROM COALESCE(user_id, '00000000-0000-0000-0000-000000000000') AND (swap_count > 0) = (swapped_at IS NOT NULL)
            AND (swapped_from IS NULL OR swap_count > 0));
        CREATE INDEX ix_purchases_swapped ON purchases (swapped_from, id) WHERE swapped_from IS NOT NULL;
        """,
        SwapGuard, SwapSettle,
        SwapFinalize,
        OrReplace(Purge).Replace("AND debt = 0 AND state", "AND debt = 0 AND swap_debt = 0 AND state"),
        """
        CREATE FUNCTION limiar_swap_manual_credit(p_id bigint, p_from uuid, p_to uuid, p_debt bigint, p_now timestamptz) RETURNS boolean
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        BEGIN
          UPDATE purchases SET user_id = p_to, swapped_from = p_from, swapped_at = p_now, swap_count = swap_count + 1, swap_debt = p_debt
           WHERE id = p_id AND user_id = p_from AND p_to <> p_from AND store = 'apple' AND state = 'credited' AND NOT is_test
             AND intent_id IS NULL AND device_mark IS NULL AND swap_debt = 0 AND p_debt IS NOT NULL AND p_now IS NOT NULL;
          RETURN FOUND;
        END $$;
        REVOKE EXECUTE ON FUNCTION limiar_swap_manual_credit(bigint, uuid, uuid, bigint, timestamptz) FROM PUBLIC;
        """);

    public static string SwapDown => string.Join("\n\n",
        "DROP FUNCTION limiar_swap_manual_credit(bigint, uuid, uuid, bigint, timestamptz);", OrReplace(Purge), PresenterFinalize, OrReplace(Settle), PresenterGuard,
        "ALTER TABLE purchases DROP COLUMN swapped_from, DROP COLUMN swapped_at, DROP COLUMN swap_count, DROP COLUMN swap_debt;");
}
