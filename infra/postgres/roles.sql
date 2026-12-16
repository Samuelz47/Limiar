-- Papéis e banco do Limiar (M4-T15, P-86, SEC-M4L-05, condição da D-052). Roda UMA vez, no primeiro boot do volume
-- (init/10-roles.sh), como superusuário, via psql. Variáveis do psql: owner_pw e app_pw (senhas dos dois papéis).
--
--   limiar_owner  dono do banco e das tabelas; só as migrações conectam com ele (migrate/). A api NUNCA.
--   limiar_app    papel da api. Não é dono de nada: sem ALTER/DROP/TRUNCATE/CREATE, sem TRIGGER, sem DELETE nos
--                 ledgers, UPDATE só nas colunas listadas em grants.sql. Por isso não consegue desligar o trigger
--                 append-only do chip_ledger/house_ledger (`ALTER TABLE … DISABLE TRIGGER` exige ser dono).
\set ON_ERROR_STOP on

CREATE ROLE limiar_owner LOGIN PASSWORD :'owner_pw'
  NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS CONNECTION LIMIT 5;
CREATE ROLE limiar_app LOGIN PASSWORD :'app_pw'
  NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT CONNECTION LIMIT 24;

CREATE DATABASE limiar OWNER limiar_owner ENCODING 'UTF8';

-- Ninguém além dos dois conecta no banco do Limiar; nem o PUBLIC no `postgres` (o pg_hba.conf já fecha pela rede).
REVOKE ALL ON DATABASE limiar FROM PUBLIC;
GRANT CONNECT ON DATABASE limiar TO limiar_owner, limiar_app;
REVOKE ALL ON DATABASE postgres FROM PUBLIC;

\connect limiar

-- O schema public fica do dono (pg_database_owner = limiar_owner). O PUBLIC perde USAGE/CREATE; a api só ganha USAGE.
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT ALL ON SCHEMA public TO limiar_owner;
GRANT USAGE ON SCHEMA public TO limiar_app;
