namespace Limiar.Persistence;

/// <summary>
/// Trava de restauração (03 §3.8.6 e §5.3, P-572, D-214): a marca da última batida da api, o registro das liberações e as duas funções.
/// SQL à mão, como a compra. O prazo de 1 hora fica aqui dentro, para a api e os scripts de <c>infra/backup</c> usarem o mesmo.
/// </summary>
internal static class RestoreModel
{
    public const string Up = """
        CREATE TABLE server_heartbeat (
          id                boolean PRIMARY KEY DEFAULT true CHECK (id),
          beat_at           timestamptz NOT NULL,
          reapplied_at      timestamptz,
          reapplied_list_at timestamptz
        );
        -- Banco que já tinha contas nasce com a última atividade gravada, e não com a hora da migração: um dump anterior a ela,
        -- restaurado e migrado, também fica preso.
        INSERT INTO server_heartbeat (beat_at)
        SELECT COALESCE(greatest((SELECT max(last_seen_at) FROM users WHERE status <> 'deleted'), (SELECT max(created_at) FROM chip_ledger)), now());

        CREATE TABLE restore_releases (
          id                bigserial PRIMARY KEY,
          released_at       timestamptz NOT NULL DEFAULT now(),
          kind              varchar(10) NOT NULL CHECK (kind IN ('restaurado','parada')),
          previous_beat     timestamptz,
          reapplied_at      timestamptz,
          reapplied_list_at timestamptz,
          lists_checked     boolean NOT NULL,
          forced            boolean NOT NULL,
          operator          varchar(40) NOT NULL,
          reason            varchar(500) NOT NULL
        );

        CREATE FUNCTION limiar_restore_hold() RETURNS text
          LANGUAGE sql STABLE SET search_path = pg_catalog, public, pg_temp AS $$
          SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM users) THEN NULL
                      WHEN h.beat_at IS NULL THEN 'missing'
                      WHEN h.beat_at < now() - interval '1 hour' THEN 'old'
                      WHEN h.beat_at > now() + interval '5 minutes' THEN 'future' END
            FROM (SELECT (SELECT beat_at FROM server_heartbeat) AS beat_at) h;
        $$;

        CREATE FUNCTION limiar_heartbeat() RETURNS boolean
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, public, pg_temp AS $$
        BEGIN
          IF limiar_restore_hold() IS NOT NULL THEN RETURN false; END IF;
          INSERT INTO server_heartbeat (beat_at) VALUES (now())
              ON CONFLICT (id) DO UPDATE SET beat_at = excluded.beat_at, reapplied_at = NULL, reapplied_list_at = NULL;
          RETURN true;
        END $$;
        REVOKE EXECUTE ON FUNCTION limiar_restore_hold(), limiar_heartbeat() FROM PUBLIC;
        """;

    public const string Down = """
        DROP FUNCTION limiar_heartbeat();
        DROP FUNCTION limiar_restore_hold();
        DROP TABLE restore_releases;
        DROP TABLE server_heartbeat;
        """;
}
