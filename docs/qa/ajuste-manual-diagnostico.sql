-- Diagnóstico do ajuste manual de fichas (P-152). SÓ LEITURA. Roteiro: docs/release/ajuste-manual-de-fichas.md.
--
--   sem parâmetro           lista as mesas com diferença entre o ledger e o escrow, e o que já foi decidido
--   -v mesa=<id>            abre uma mesa: números, contas, operações, ajustes e devido sugerido
--   -v ate_mao=<n>          (com mesa) usa a mão n, e não a última do histórico, no devido sugerido
--
-- Papel: limiar_app. Tudo sai de um snapshot só (REPEATABLE READ, READ ONLY).
--
-- Contas:
--   diferenca = Σ débitos − estornos − pagamentos da mesa (chip_ledger + house_ledger) − Σ escrow da mesa.
--               É a mesma conta do alerta 4404 e da INV-02-LEDGER (LedgerService.AuditTableAsync).
--   ajustado  = Σ admin_adjust com ref_id = mesa. O servidor NÃO vê este número: a diferença dele não muda com o ajuste.
--   pendente  = diferenca − ajustado. É o que falta tratar; 0 = mesa limpa.
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?mesa} \else \set mesa '' \endif
\if :{?ate_mao} \else \set ate_mao '' \endif
SELECT :'mesa' <> '' AS uma_mesa \gset

BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;

\if :uma_mesa

\echo '== D1 · a mesa (pendente 0 = limpa; escrow_linhas > 0 = NAO ajustar ainda) =='
SELECT m.mesa, m.ledger, m.escrow, m.escrow_linhas, m.ledger - m.escrow AS diferenca, m.ajustado,
       m.ledger - m.escrow - m.ajustado AS pendente,
       CASE WHEN NOT m.existe THEN 'mesa desconhecida: confira o id'
            WHEN m.escrow_linhas > 0 THEN 'ESPERAR: ainda ha escrow'
            WHEN m.ledger - m.escrow - m.ajustado = 0 THEN 'limpa'
            WHEN m.ledger - m.escrow - m.ajustado > 0 THEN 'faltam fichas a alguem'
            ELSE 'fichas pagas a mais' END AS situacao
FROM (SELECT :'mesa' AS mesa,
             (SELECT COALESCE(-sum(delta), 0) FROM chip_ledger
               WHERE ref_id = :'mesa' AND reason IN ('table_buyin', 'table_cashout', 'crash_refund'))::bigint
           + (SELECT COALESCE(-sum(delta), 0) FROM house_ledger WHERE ref_id = :'mesa')::bigint AS ledger,
             (SELECT COALESCE(sum(stack), 0) FROM table_escrow WHERE table_id = :'mesa')::bigint AS escrow,
             (SELECT count(*) FROM table_escrow WHERE table_id = :'mesa') AS escrow_linhas,
             (SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE ref_id = :'mesa' AND reason = 'admin_adjust')::bigint AS ajustado,
             EXISTS (SELECT 1 FROM wallet_operations WHERE table_id = :'mesa') AS existe) m;

\echo '== D2 · operacoes da mesa, em ordem (recusa preenchida = estornada) =='
SELECT created_at, kind AS operacao, seat AS assento, COALESCE(user_id::text, 'bot') AS conta, amount AS valor,
       outcome AS recusa, idempotency_key AS chave
FROM wallet_operations WHERE table_id = :'mesa' ORDER BY created_at, idempotency_key;

\echo '== D3 · escrow que ainda resta (volta sozinho; nao se ajusta) =='
SELECT seat AS assento, COALESCE(user_id::text, 'bot') AS conta, stack, hand_number AS mao, updated_at
FROM table_escrow WHERE table_id = :'mesa' ORDER BY seat;

\echo '== D4 · ultimas maos da mesa no historico (some 30 dias depois) =='
SELECT hand_number AS mao, ended_at, hand_id FROM hand_history WHERE table_id = :'mesa' ORDER BY hand_number DESC LIMIT 5;

\echo '== D5 · devido sugerido por assento: stack no fim da mao + entradas depois dela - pagamentos depois dela =='
WITH mao AS (
  SELECT hand_number, ended_at, summary FROM hand_history
   WHERE table_id = :'mesa' AND (:'ate_mao' = '' OR hand_number = NULLIF(:'ate_mao', '')::bigint)
   ORDER BY hand_number DESC LIMIT 1
), fim AS ( -- stack de cada participante no fim da mão (PotsAwarded.stacks) e a conta dele (seats)
  SELECT (a->>'seat')::int AS seat, (a->>'amount')::bigint AS stack,
         (SELECT s->>'userId' FROM jsonb_array_elements(mao.summary->'seats') s WHERE (s->>'seat')::int = (a->>'seat')::int) AS conta
  FROM mao, jsonb_array_elements(mao.summary->'events') ev, jsonb_array_elements(ev->'data'->'stacks') a
  WHERE ev->>'type' = 'PotsAwarded'
), depois AS (
  SELECT o.seat::int AS seat, o.user_id::text AS conta,
         COALESCE(sum(o.amount) FILTER (WHERE o.kind IN ('buyin', 'topup')), 0) AS entradas,
         COALESCE(sum(o.amount) FILTER (WHERE o.kind IN ('cashout', 'crash', 'revert')), 0) AS pagamentos
  FROM wallet_operations o, mao
  -- a compra recusada antes de debitar (outcome sem estorno) não tem lançamento e não conta
  WHERE o.table_id = :'mesa' AND o.created_at > mao.ended_at
    AND (o.outcome IS NULL OR EXISTS (SELECT 1 FROM wallet_operations r WHERE r.idempotency_key = 'revert:' || o.idempotency_key))
  GROUP BY 1, 2
)
SELECT (SELECT hand_number FROM mao) AS mao, k.seat AS assento, COALESCE(k.conta, 'bot') AS conta,
       COALESCE(f.stack, 0) AS stack_no_fim, COALESCE(d.entradas, 0) AS entradas_depois, COALESCE(d.pagamentos, 0) AS pago_depois,
       COALESCE(f.stack, 0) + COALESCE(d.entradas, 0) - COALESCE(d.pagamentos, 0) AS devido_sugerido
FROM (SELECT seat, conta FROM fim UNION SELECT seat, conta FROM depois) k
LEFT JOIN fim f ON f.seat = k.seat AND f.conta IS NOT DISTINCT FROM k.conta
LEFT JOIN depois d ON d.seat = k.seat AND d.conta IS NOT DISTINCT FROM k.conta
ORDER BY 2, 3;

\echo '== D6 · contas da mesa: saldo atual e se a carteira bate com o ledger =='
SELECT w.user_id AS conta, w.balance AS saldo,
       w.balance = COALESCE((SELECT sum(l.delta) FROM chip_ledger l WHERE l.user_id = w.user_id), 0) AS carteira_ok,
       (SELECT e.table_id FROM table_escrow e WHERE e.user_id = w.user_id) AS sentado_em
FROM wallets w WHERE w.user_id IN (SELECT user_id FROM wallet_operations WHERE table_id = :'mesa') ORDER BY 1;

\echo '== D7 · ajustes ja lancados nesta mesa =='
SELECT created_at, user_id AS conta, delta AS valor, balance_after AS saldo_depois, idempotency_key AS chave
FROM chip_ledger WHERE ref_id = :'mesa' AND reason = 'admin_adjust' ORDER BY id;

\echo '== D8 · registros (motivo e operador) desta mesa =='
SELECT id, created_at, jsonb_pretty(details) AS registro
FROM security_flags WHERE kind = 'manual_adjust' AND details->>'mesa' = :'mesa' ORDER BY id;

\else

\echo '== D0 · mesas com diferenca (ledger - escrow) e o que falta tratar =='
WITH led AS (
  SELECT ref_id AS mesa, -sum(delta) AS ledger FROM (
    SELECT ref_id, delta FROM chip_ledger WHERE reason IN ('table_buyin', 'table_cashout', 'crash_refund')
    UNION ALL SELECT ref_id, delta FROM house_ledger) l
  WHERE ref_id IS NOT NULL GROUP BY ref_id
), esc AS (SELECT table_id AS mesa, sum(stack) AS escrow, count(*) AS linhas FROM table_escrow GROUP BY table_id
), aj AS (SELECT ref_id AS mesa, sum(delta) AS ajustado FROM chip_ledger WHERE reason = 'admin_adjust' AND ref_id IS NOT NULL GROUP BY ref_id
), m AS (
  SELECT mesa, COALESCE(ledger, 0) AS ledger, COALESCE(escrow, 0) AS escrow, COALESCE(linhas, 0) AS linhas, COALESCE(ajustado, 0) AS ajustado
  FROM led FULL JOIN esc USING (mesa) LEFT JOIN aj USING (mesa)
)
SELECT mesa, ledger - escrow AS diferenca, ajustado, ledger - escrow - ajustado AS pendente,
       CASE WHEN linhas > 0 THEN 'ESPERAR: ainda ha escrow'
            WHEN ledger - escrow - ajustado = 0 THEN 'limpa (ajustada)'
            WHEN ledger - escrow - ajustado =
                 (SELECT (f.details->>'pendente_depois')::numeric FROM security_flags f
                   WHERE f.kind = 'manual_adjust' AND f.details->>'mesa' = m.mesa AND f.details->>'acao' = 'encerrar'
                   ORDER BY f.id DESC LIMIT 1) THEN 'encerrada sem ajuste'
            ELSE 'TRATAR' END AS situacao
FROM m WHERE ledger <> escrow OR ajustado <> 0 ORDER BY mesa;

\endif

-- Conservação do sistema inteiro. Aqui "esperado" conta todo admin_adjust como ficha nova, e "ajuste_de_mesa" mostra quanto dele é
-- só devolução de ficha perdida (ou retirada de ficha paga a mais). A A1 de economy-queries.sql já tira o ajuste de mesa da conta
-- (P-507): depois do ajuste ela volta a ok = t, e uma mesa encerrada sem ajuste a deixa em ok = f, com a diferença = −pendente.
\echo '== D9 · conservacao: explicada = true se toda diferenca do sistema esta em alguma mesa =='
WITH s AS (
  SELECT (SELECT COALESCE(sum(balance), 0) FROM wallets) + (SELECT COALESCE(sum(stack), 0) FROM table_escrow)
       + (SELECT COALESCE(sum(balance), 0) FROM house_accounts) AS sistema,
         (SELECT COALESCE(sum(delta), 0) FROM chip_ledger
           WHERE reason IN ('signup_grant', 'daily_login', 'ad_reward', 'shop_purchase', 'admin_adjust', 'account_deleted',
                          'chip_purchase', 'purchase_refund', 'purchase_refund_reversed')) AS esperado,
         (SELECT COALESCE(sum(l.delta), 0) FROM chip_ledger l WHERE l.reason = 'admin_adjust'
            AND EXISTS (SELECT 1 FROM wallet_operations o WHERE o.table_id = l.ref_id)) AS ajuste_de_mesa,
         (SELECT COALESCE(-sum(delta), 0) FROM chip_ledger WHERE reason IN ('table_buyin', 'table_cashout', 'crash_refund'))
       + (SELECT COALESCE(-sum(delta), 0) FROM house_ledger) - (SELECT COALESCE(sum(stack), 0) FROM table_escrow) AS diferenca_mesas
)
SELECT sistema, esperado, sistema - esperado AS diferenca, ajuste_de_mesa,
       diferenca_mesas - ajuste_de_mesa AS pendente_mesas, sistema - esperado = -diferenca_mesas AS explicada
FROM s;

COMMIT;
