-- Acha a conta de um pedido de exclusão feito pela web (docs/03 §3.8.6). SÓ LEITURA. Papel: limiar_app.
--
--   Com o código da conta:   -v conta=<uuid>
--   Sem o código: o nome e DOIS fatos que a mesa não mostra:
--     -v nome=<nome de exibição>  e dois destes:  -v mes=<AAAA-MM do cadastro, UTC>  -v tema=<sku do tema de mesa comprado>
--     -v loja=<google|apple|nenhuma>
--   (O número do recibo entra aqui com a compra de fichas, M4-T39.)
--
-- Nome, último dia de jogo, saldo, avatar e verso não contam: um adversário os vê na mesa (SEC-R222-02). Só mostra o código se
-- UMA conta casar; com zero ou várias, nada é agendado: não se exclui por palpite.
-- A resposta ao e-mail é SEMPRE a mesma, ache ou não: "Recebemos o pedido. Se os dados baterem, a exclusão sai em até 30 dias. Se
-- quiser, mande o código da conta (Perfil do app) ou mais dados." Uma resposta diferente contaria que a conta existe.
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?conta} \else \set conta '' \endif
\if :{?nome} \else \set nome '' \endif
\if :{?mes} \else \set mes '' \endif
\if :{?tema} \else \set tema '' \endif
\if :{?loja} \else \set loja '' \endif

BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SELECT set_config('limiar.conta', :'conta', true), set_config('limiar.nome', :'nome', true), set_config('limiar.mes', :'mes', true),
       set_config('limiar.tema', :'tema', true), set_config('limiar.loja', :'loja', true) \g /dev/null
DO $conferir$
BEGIN
  IF current_setting('limiar.conta') <> '' THEN
    IF current_setting('limiar.conta') !~ '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$' THEN
      RAISE EXCEPTION 'RECUSADO: -v conta tem de ser o uuid da conta'; END IF;
    RETURN;
  END IF;
  IF current_setting('limiar.nome') = '' THEN RAISE EXCEPTION 'RECUSADO: falta -v conta, ou -v nome com dois fatos'; END IF;
  IF (current_setting('limiar.mes') <> '')::int + (current_setting('limiar.tema') <> '')::int + (current_setting('limiar.loja') <> '')::int < 2 THEN
    RAISE EXCEPTION 'RECUSADO: o nome precisa de dois fatos (mes, tema, loja)'; END IF;
  IF current_setting('limiar.mes') !~ '^([0-9]{4}-(0[1-9]|1[0-2]))?$' THEN RAISE EXCEPTION 'RECUSADO: -v mes e AAAA-MM'; END IF;
  IF current_setting('limiar.loja') NOT IN ('', 'google', 'apple', 'nenhuma') THEN RAISE EXCEPTION 'RECUSADO: -v loja e google, apple ou nenhuma'; END IF;
END
$conferir$;

WITH achadas AS (
  SELECT u.id, u.status, u.deletion_scheduled_at FROM users u
   WHERE u.status IN ('active', 'banned')
     AND CASE WHEN :'conta' <> '' THEN u.id::text = lower(:'conta') ELSE
           u.display_name = :'nome'
           AND (:'mes' = '' OR to_char(u.created_at AT TIME ZONE 'UTC', 'YYYY-MM') = :'mes')
           -- tema COMPRADO: os grátis todo mundo tem
           AND (:'tema' = '' OR EXISTS (SELECT 1 FROM user_cosmetics uc JOIN cosmetics c ON c.id = uc.cosmetic_id
                 WHERE uc.user_id = u.id AND c.sku = :'tema' AND c.type = 'table_theme' AND c.price > 0))
           AND (:'loja' = '' OR (:'loja' = 'nenhuma' AND NOT EXISTS (SELECT 1 FROM auth_identities i WHERE i.user_id = u.id AND i.provider <> 'guest'))
                OR EXISTS (SELECT 1 FROM auth_identities i WHERE i.user_id = u.id AND i.provider = :'loja'))
         END
)
SELECT CASE count(*) WHEN 0 THEN 'NENHUMA conta' WHEN 1 THEN 'UMA conta' ELSE 'VARIAS contas: nao agende' END AS resultado,
       CASE WHEN count(*) = 1 THEN min(id::text) END AS conta, CASE WHEN count(*) = 1 THEN min(status) END AS status,
       CASE WHEN count(*) = 1 THEN min(deletion_scheduled_at) END AS ja_agendada_para,
       CASE WHEN count(*) <> 1 THEN NULL WHEN :'conta' <> '' THEN 'codigo' WHEN :'tema' <> '' THEN 'tema' ELSE 'mes-e-loja' END AS prova
  FROM achadas;
COMMIT;
