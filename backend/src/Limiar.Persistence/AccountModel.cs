namespace Limiar.Persistence;

/// <summary>
/// Objetos do banco que o EF não modela para a exclusão de conta (03 §5.1, D-177): o trigger do status, as marcas de bônus das
/// contas antigas e as funções do <c>limiar_owner</c>. O <c>limiar_app</c> não tem <c>DELETE</c> nas tabelas da conta nem
/// <c>UPDATE</c> de <c>users.status</c>: ele só executa estas funções (<c>grants.sql</c>). Todas são <c>SECURITY DEFINER</c> com
/// <c>search_path</c> fixo e sem SQL dinâmico.
/// </summary>
internal static class AccountModel
{
    public const string Up = """
        -- Bônus já usado: as contas anteriores guardavam o hash do aparelho na chave do ledger, que não se edita.
        INSERT INTO signup_marks (subject_hash)
        SELECT sha256(convert_to('limiar:mark:device:', 'UTF8') || decode(substr(idempotency_key, 8), 'hex'))
          FROM chip_ledger WHERE reason = 'signup_grant' AND idempotency_key ~ '^signup:[0-9a-f]{64}$'
        ON CONFLICT DO NOTHING;

        -- Conta excluída não volta, e a que está saindo só pode terminar de sair.
        CREATE FUNCTION limiar_users_status_guard() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          RAISE EXCEPTION 'users: a conta em % não passa para %', OLD.status, NEW.status USING ERRCODE = 'restrict_violation';
        END $$;
        CREATE TRIGGER users_status_guard BEFORE UPDATE ON users
          FOR EACH ROW WHEN (NEW.status IS DISTINCT FROM OLD.status
            AND (OLD.status = 'deleted' OR (OLD.status = 'deleting' AND NEW.status <> 'deleted')))
          EXECUTE FUNCTION limiar_users_status_guard();

        -- Passo 1 da exclusão (03 §3.8.6). Interna: quem chama já travou a linha de users e conferiu o status.
        CREATE FUNCTION limiar_mark_deleting(p_user uuid, p_source text) RETURNS void
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        BEGIN
          -- Conta banida: o perfil da loja fica bloqueado até a marca vencer, senão excluir e entrar de novo limparia o banimento.
          INSERT INTO signup_marks (subject_hash, blocked)
          SELECT sha256(convert_to('limiar:mark:store:' || i.provider_subject, 'UTF8')), true
            FROM auth_identities i JOIN users u ON u.id = i.user_id
           WHERE i.user_id = p_user AND i.provider <> 'guest' AND u.status = 'banned'
           ORDER BY 1
          ON CONFLICT (subject_hash) DO UPDATE SET blocked = true;
          UPDATE users SET status = 'deleting', deletion_requested_at = now(), deletion_source = p_source,
                           deletion_scheduled_at = NULL, deletion_opened_at = NULL, deletion_by_code = NULL
           WHERE id = p_user;
          DELETE FROM refresh_tokens WHERE user_id = p_user;
        END $$;

        -- 'app': marca agora. 'web': agenda para daqui a p_wait (7 dias ou mais). Devolve o que aconteceu.
        CREATE FUNCTION limiar_request_deletion(p_user uuid, p_source text, p_wait interval, p_by_code boolean) RETURNS text
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        DECLARE v_status text; v_scheduled timestamptz;
        BEGIN
          SELECT status, deletion_scheduled_at INTO v_status, v_scheduled FROM users WHERE id = p_user FOR NO KEY UPDATE;
          IF NOT FOUND THEN RETURN 'unknown'; END IF;
          IF v_status IN ('deleting', 'deleted') THEN RETURN v_status; END IF;
          IF p_source = 'app' THEN
            PERFORM limiar_mark_deleting(p_user, 'app');
            RETURN 'marked';
          END IF;
          IF p_source IS DISTINCT FROM 'web' OR p_by_code IS NULL OR p_wait IS NULL OR p_wait < interval '168 hours' THEN
            RAISE EXCEPTION 'limiar_request_deletion: origem ou espera inválida' USING ERRCODE = 'invalid_parameter_value';
          END IF;
          IF v_scheduled IS NOT NULL THEN RETURN 'already_scheduled'; END IF;
          UPDATE users SET deletion_source = 'web', deletion_opened_at = now(), deletion_scheduled_at = now() + p_wait,
                           deletion_by_code = p_by_code
           WHERE id = p_user;
          RETURN 'scheduled';
        END $$;

        CREATE FUNCTION limiar_cancel_deletion(p_user uuid) RETURNS boolean
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        BEGIN
          UPDATE users SET deletion_source = NULL, deletion_opened_at = NULL, deletion_scheduled_at = NULL, deletion_by_code = NULL
           WHERE id = p_user AND status IN ('active', 'banned') AND deletion_scheduled_at IS NOT NULL;
          RETURN FOUND;
        END $$;

        -- Vencimento do pedido pela web. Sem o código da conta, o uso durante a espera derruba o pedido. Conta suspensa não é usada:
        -- abrir o app dela só mostra o aviso, e a web é o único caminho que ela tem para pedir a exclusão.
        CREATE FUNCTION limiar_expire_deletion_wait(p_user uuid) RETURNS text
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        DECLARE v users%ROWTYPE;
        BEGIN
          SELECT * INTO v FROM users WHERE id = p_user FOR NO KEY UPDATE;
          IF NOT FOUND OR v.status NOT IN ('active', 'banned') OR v.deletion_scheduled_at IS NULL OR v.deletion_scheduled_at > now() THEN
            RETURN 'not_due';
          END IF;
          IF v.status = 'active' AND NOT v.deletion_by_code AND v.last_seen_at > v.deletion_opened_at THEN
            PERFORM limiar_cancel_deletion(p_user);
            RETURN 'dropped';
          END IF;
          PERFORM limiar_mark_deleting(p_user, 'web');
          RETURN 'marked';
        END $$;

        -- Passo 3 da exclusão, inteiro. Sem escrow não há crédito de mesa pendente: todo crédito de mesa apaga o escrow.
        CREATE FUNCTION limiar_finalize_deletion(p_user uuid) RETURNS text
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

        -- Limpeza diária (03 §3.8.8), um lote por chamada. Os prazos ficam aqui, no dono: a api não os encurta.
        CREATE FUNCTION limiar_purge_personal_data(p_batch integer,
            OUT signup_hashes integer, OUT refresh_keys integer, OUT ad_sessions_gone integer, OUT flags integer, OUT marks integer)
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        DECLARE v_ids bigint[];
        BEGIN
          IF p_batch IS NULL OR p_batch NOT BETWEEN 1 AND 10000 THEN
            RAISE EXCEPTION 'limiar_purge_personal_data: lote fora de 1 a 10000' USING ERRCODE = 'invalid_parameter_value';
          END IF;

          UPDATE users SET signup_ip_hash = NULL, signup_net_hash = NULL WHERE id IN (
            SELECT id FROM users WHERE (signup_ip_hash IS NOT NULL OR signup_net_hash IS NOT NULL)
              AND created_at < now() - interval '192 hours' LIMIT p_batch FOR NO KEY UPDATE SKIP LOCKED);
          GET DIAGNOSTICS signup_hashes = ROW_COUNT;

          v_ids := ARRAY(SELECT id FROM refresh_tokens WHERE expires_at < now() ORDER BY expires_at, id LIMIT p_batch FOR UPDATE SKIP LOCKED);
          UPDATE refresh_tokens SET replaced_by = NULL WHERE replaced_by = ANY (v_ids);
          DELETE FROM refresh_tokens WHERE id = ANY (v_ids);
          GET DIAGNOSTICS refresh_keys = ROW_COUNT;

          DELETE FROM ad_sessions WHERE nonce = ANY (ARRAY(
            SELECT nonce FROM ad_sessions WHERE expires_at < now() - interval '168 hours' LIMIT p_batch FOR UPDATE SKIP LOCKED));
          GET DIAGNOSTICS ad_sessions_gone = ROW_COUNT;

          -- manual_adjust e flag_review explicam lançamentos do ledger: ficam.
          DELETE FROM security_flags WHERE id = ANY (ARRAY(
            SELECT id FROM security_flags WHERE kind NOT IN ('manual_adjust', 'flag_review') AND created_at < now() - interval '4320 hours'
             LIMIT p_batch FOR UPDATE SKIP LOCKED));
          GET DIAGNOSTICS flags = ROW_COUNT;

          DELETE FROM signup_marks WHERE subject_hash = ANY (ARRAY(
            SELECT subject_hash FROM signup_marks WHERE release_on <= (now() AT TIME ZONE 'UTC')::date LIMIT p_batch FOR UPDATE SKIP LOCKED));
          GET DIAGNOSTICS marks = ROW_COUNT;
        END $$;

        REVOKE EXECUTE ON FUNCTION limiar_mark_deleting(uuid, text), limiar_request_deletion(uuid, text, interval, boolean),
          limiar_cancel_deletion(uuid), limiar_expire_deletion_wait(uuid), limiar_finalize_deletion(uuid),
          limiar_purge_personal_data(integer) FROM PUBLIC;
        """;

    /// <summary>O texto original de uma função deste arquivo, para o <c>Down</c> de uma migração que a trocou.</summary>
    public static string Original(string function)
    {
        var start = Up.IndexOf($"CREATE FUNCTION {function}(", StringComparison.Ordinal);
        var end = Up.IndexOf("END $$;", start, StringComparison.Ordinal);
        return Up[start..(end + "END $$;".Length)];
    }

    public const string Down = """
        DROP FUNCTION limiar_purge_personal_data(integer);
        DROP FUNCTION limiar_finalize_deletion(uuid);
        DROP FUNCTION limiar_expire_deletion_wait(uuid);
        DROP FUNCTION limiar_cancel_deletion(uuid);
        DROP FUNCTION limiar_request_deletion(uuid, text, interval, boolean);
        DROP FUNCTION limiar_mark_deleting(uuid, text);
        DROP TRIGGER users_status_guard ON users;
        DROP FUNCTION limiar_users_status_guard();
        """;
}
