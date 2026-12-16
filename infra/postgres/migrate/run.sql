-- Um psql, uma sessão: o advisory lock (dois deploys ao mesmo tempo viram um só) vale até o fim das migrações e dos grants.
SELECT pg_advisory_lock(7236001);
\echo == migrações (EF, idempotentes)
\i /migrate/schema.sql
\echo == grants do limiar_app
\i /migrate/grants.sql
\echo == migrações aplicadas
SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1;
SELECT pg_advisory_unlock(7236001);
