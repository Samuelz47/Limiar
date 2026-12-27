-- Painel de saúde econômica (docs/02 §5) e auditoria de conservação (P-103). M4-T12.
--
-- Só leitura. Rodar com o papel de relatório/dono sobre o staging:
--   psql "$LIMIAR_DB" -f docs/qa/economy-queries.sql
--   psql "$LIMIAR_DB" -v window_days=14 -v day=2026-12-18 -f docs/qa/economy-queries.sql
--
-- Parâmetros (psql -v; os padrões valem quando ausentes):
--   window_days  janela das métricas M1, M2, M4 e M5 (padrão 7, que é a janela de 02 §5).
--   day          dia UTC da métrica M3 (padrão: hoje). Rodar a consulta no fechamento do dia (ver M3).
--   cohort_age   idade da coorte da M5, em dias (padrão 7: "D7").
--
-- Esquema: migrações de backend/src/Limiar.Persistence/Migrations (DDL espelhado em docs/03 §5). Dia = dia civil UTC
-- (02 §1.4). Fichas têm 4 origens em chip_ledger.reason:
--   faucets de 02 §1: signup_grant, daily_login, ad_reward      (delta > 0)
--   ralo de 02 §1/§4: shop_purchase                             (delta < 0)
--   saída por exclusão de conta: account_deleted                (delta < 0; 03 §3.8.6; não é ralo e não entra nas métricas)
--   compra com dinheiro real (02 §8): chip_purchase, purchase_refund_reversed (> 0) e purchase_refund (< 0); a soma dos três são as
--     "compras líquidas". Fonte paga: não é faucet. A dívida de um reembolso não está no ledger: só o que foi debitado entra.
--   movimento interno de mesa: table_buyin, table_cashout, crash_refund (carteira <-> escrow; soma zero no sistema)
--   fora da economia: admin_adjust (ajuste manual; nunca entra nas métricas). Na auditoria de conservação conta conforme o caso:
--     de mesa (ref_id = mesa com operação em wallet_operations): devolve ficha perdida ou retira ficha paga a mais; não é
--     ficha nova (quadro D9 de ajuste-manual-diagnostico.sql);
--     comum (qualquer outro): cria ou destrói ficha, como um faucet.
--
-- Sinais que cada consulta imprime: coluna `na_meta` (true/false) conforme a tabela de alvos de 02 §5.
-- Os alvos moram só em 02 §5. Mudou o alvo lá, mude o literal da coluna `na_meta` aqui.

\set ON_ERROR_STOP on
\if :{?window_days} \else \set window_days 7 \endif
\if :{?cohort_age} \else \set cohort_age 7 \endif
\if :{?day} \else \set day `date -u +%F` \endif
\pset null '-'

-- ---------------------------------------------------------------------------------------------------------------------
-- M1 · Faucet médio por DAU/dia (alvo 800–1.400)
-- DAU do dia = contas com qualquer lançamento no chip_ledger naquele dia UTC (resgate, anúncio, compra, buy-in, cash-out; a
-- exclusão da conta também lança, se havia saldo).
-- Limitação: quem só abre o app, sem resgatar nem sentar, não aparece no ledger e fica fora do DAU, o que pode
-- superestimar a métrica. Quando existir tabela de sessões, trocar a CTE `dau`.
-- A última linha é o dia UTC em curso (parcial): fica abaixo da meta até o fim do dia, ignore-a no alerta.
-- `faucet_total` inclui o bônus de cadastro (dia de pico de cadastro empurra a média); `faucet_recorrente` tira o
-- cadastro e mostra o que o jogador que volta ganha por dia. O alvo vale para `faucet_total` por DAU.
-- admin_adjust não é faucet de 02 §1: sai das duas colunas.
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== M1 · faucet por DAU/dia (alvo 800-1400) =='
WITH win AS (
  SELECT ((now() AT TIME ZONE 'UTC')::date - (:window_days - 1)) AS first_day
), led AS (
  SELECT (l.created_at AT TIME ZONE 'UTC')::date AS dia, l.user_id, l.delta, l.reason
  FROM chip_ledger l, win
  WHERE l.created_at >= win.first_day::timestamp AT TIME ZONE 'UTC'
), dias AS (
  SELECT dia,
         count(DISTINCT user_id) AS dau,
         COALESCE(sum(delta) FILTER (WHERE reason IN ('signup_grant', 'daily_login', 'ad_reward')), 0) AS faucet_total,
         COALESCE(sum(delta) FILTER (WHERE reason IN ('daily_login', 'ad_reward')), 0) AS faucet_recorrente
  FROM led GROUP BY dia
)
SELECT dia, dau, faucet_total, faucet_recorrente,
       round(faucet_total::numeric / dau, 1) AS faucet_por_dau,
       round(faucet_recorrente::numeric / dau, 1) AS recorrente_por_dau,
       (faucet_total::numeric / dau) BETWEEN 800 AND 1400 AS na_meta
FROM dias ORDER BY dia;

-- Média da janela (soma dos faucets / soma dos DAU-dia): um número só para o painel.
WITH led AS (
  SELECT (l.created_at AT TIME ZONE 'UTC')::date AS dia, l.user_id, l.delta, l.reason
  FROM chip_ledger l
  WHERE l.created_at >= ((now() AT TIME ZONE 'UTC')::date - (:window_days - 1))::timestamp AT TIME ZONE 'UTC'
), por_dia AS (
  SELECT dia, count(DISTINCT user_id) AS dau,
         COALESCE(sum(delta) FILTER (WHERE reason IN ('signup_grant', 'daily_login', 'ad_reward')), 0) AS faucet
  FROM led GROUP BY dia
)
SELECT :window_days AS janela_dias, COALESCE(sum(dau), 0) AS dau_dia, COALESCE(sum(faucet), 0) AS faucet,
       round(sum(faucet)::numeric / NULLIF(sum(dau), 0), 1) AS faucet_por_dau,
       COALESCE(sum(faucet)::numeric / NULLIF(sum(dau), 0) BETWEEN 800 AND 1400, false) AS na_meta
FROM por_dia;

-- ---------------------------------------------------------------------------------------------------------------------
-- M2 · Sink (loja) / (Faucet + compras líquidas), janela de 7 dias (alvo >= 35%)
-- sink = -Σ delta de shop_purchase; faucet = signup_grant + daily_login + ad_reward (a mesma definição da M1). As compras de teste entram
-- aqui (a ficha existe); na M6 e na M7, não.
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== M2 · sink / (faucet + compras) na janela (alvo >= 35%) =='
SELECT :window_days AS janela_dias,
       COALESCE(-sum(delta) FILTER (WHERE reason = 'shop_purchase'), 0) AS sink,
       COALESCE(sum(delta) FILTER (WHERE reason IN ('signup_grant', 'daily_login', 'ad_reward')), 0) AS faucet,
       COALESCE(sum(delta) FILTER (WHERE reason IN ('chip_purchase', 'purchase_refund_reversed', 'purchase_refund')), 0) AS compras_liquidas,
       round(100.0 * -sum(delta) FILTER (WHERE reason = 'shop_purchase')
             / NULLIF(sum(delta) FILTER (WHERE reason IN ('signup_grant', 'daily_login', 'ad_reward', 'chip_purchase', 'purchase_refund_reversed', 'purchase_refund')), 0), 1) AS sink_sobre_entradas_pct,
       COALESCE(-sum(delta) FILTER (WHERE reason = 'shop_purchase')::numeric
                / NULLIF(sum(delta) FILTER (WHERE reason IN ('signup_grant', 'daily_login', 'ad_reward', 'chip_purchase', 'purchase_refund_reversed', 'purchase_refund')), 0) >= 0.35, false) AS na_meta
FROM chip_ledger
WHERE created_at >= ((now() AT TIME ZONE 'UTC')::date - (:window_days - 1))::timestamp AT TIME ZONE 'UTC';

-- ---------------------------------------------------------------------------------------------------------------------
-- M3 · % de DAU com saldo + escrow < 200 (alvo <= 15%)
-- DAU = contas com lançamento no `day`; patrimônio = wallets.balance + table_escrow.stack AGORA. O stack em mesa não está
-- no ledger (só o buy-in e o cash-out), então não dá para reconstruir o patrimônio de um dia passado: rode esta consulta
-- no fechamento do dia (ou logo depois) para que "agora" seja o fim do `day`. `:day` num dia antigo mede os jogadores
-- daquele dia pelo patrimônio de hoje, o que também serve de tendência.
-- 200 = buy-in mínimo da sala Novato (economy.json `rooms[rookie].minBuyIn`): abaixo disso a conta não entra em sala nenhuma.
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== M3 · % de DAU com patrimonio < 200 (alvo <= 15%) =='
WITH dau AS (
  SELECT DISTINCT user_id FROM chip_ledger
  WHERE created_at >= :'day'::date::timestamp AT TIME ZONE 'UTC'
    AND created_at <  (:'day'::date + 1)::timestamp AT TIME ZONE 'UTC'
), pat AS (
  SELECT d.user_id,
         COALESCE(w.balance, 0) + COALESCE((SELECT sum(e.stack) FROM table_escrow e WHERE e.user_id = d.user_id), 0) AS patrimonio
  FROM dau d LEFT JOIN wallets w ON w.user_id = d.user_id
)
SELECT :'day'::date AS dia, count(*) AS dau,
       count(*) FILTER (WHERE patrimonio < 200) AS abaixo_de_200,
       round(100.0 * count(*) FILTER (WHERE patrimonio < 200) / NULLIF(count(*), 0), 1) AS pct,
       COALESCE(count(*) FILTER (WHERE patrimonio < 200)::numeric / NULLIF(count(*), 0) <= 0.15, true) AS na_meta
FROM pat;

-- ---------------------------------------------------------------------------------------------------------------------
-- M4 · Resultado líquido da casa (bots) por sala, janela de 7 dias (alvo: entre -5% e +5% do volume apostado pelos bots)
-- Resultado dos bots na janela = Σ house_ledger.delta (buy-in/recompra saem da banca, cash-out e crash_refund voltam)
-- + o stack que os bots ainda têm em mesa (escrow `owner_type = 'bot'`), porque dinheiro em mesa não voltou à banca.
-- Aproximação declarada: o stack em mesa no INÍCIO da janela é ignorado. Com janela de 7 dias e mesas que rodam o tempo
-- todo, o erro é de no máximo alguns buy-ins por sala; um ciclo de mesas fechadas dá exato.
-- Volume apostado pelos bots = Σ (antes + ChipsAdded de BetPlaced) dos assentos de bot (`bot` = true) em
-- hand_history.summary (formato de HandHistorySink: seats[{seat,userId,bot}] + events[{type,data}]; AntesPosted.posted[], BetPlaced.chipsAdded).
-- Sinal: resultado > 0 = a casa ganha dos humanos (deflação); < 0 = a casa perde (inflação). Alvo bots.json.
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== M4 · resultado da casa por sala (alvo -5% a +5% do volume dos bots) =='
WITH win AS (
  SELECT ((now() AT TIME ZONE 'UTC')::date - (:window_days - 1))::timestamp AT TIME ZONE 'UTC' AS desde
), banca AS (
  SELECT h.tier, COALESCE(sum(h.delta), 0) AS delta_banca
  FROM house_ledger h, win WHERE h.created_at >= win.desde GROUP BY h.tier
), em_mesa AS (
  SELECT tier, sum(stack) AS stack_bots FROM table_escrow WHERE owner_type = 'bot' GROUP BY tier
), mao AS (
  SELECT hh.tier, hh.hand_id, hh.summary
  FROM hand_history hh, win WHERE hh.ended_at >= win.desde
), bots_mao AS (
  SELECT m.tier, m.hand_id,
         (SELECT COALESCE(sum((a->>'amount')::bigint), 0)
            FROM jsonb_array_elements(m.summary->'events') ev,
                 LATERAL jsonb_array_elements(ev->'data'->'posted') a
           WHERE ev->>'type' = 'AntesPosted'
             AND EXISTS (SELECT 1 FROM jsonb_array_elements(m.summary->'seats') s
                          WHERE (s->>'seat')::int = (a->>'seat')::int AND (s->>'bot')::boolean))
         +
         (SELECT COALESCE(sum((ev->'data'->>'chipsAdded')::bigint), 0)
            FROM jsonb_array_elements(m.summary->'events') ev
           WHERE ev->>'type' = 'BetPlaced'
             AND EXISTS (SELECT 1 FROM jsonb_array_elements(m.summary->'seats') s
                          WHERE (s->>'seat')::int = (ev->'data'->>'seat')::int AND (s->>'bot')::boolean)) AS apostado
  FROM mao m
), volume AS (
  SELECT tier, count(*) AS maos, sum(apostado) AS volume_bots FROM bots_mao GROUP BY tier
), por_sala AS (
  SELECT t.tier,
         COALESCE(v.maos, 0) AS maos, COALESCE(v.volume_bots, 0) AS volume_bots,
         COALESCE(b.delta_banca, 0) + COALESCE(e.stack_bots, 0) AS resultado_bots
  FROM unnest(enum_range(NULL::room_tier)) t(tier)
  LEFT JOIN volume v USING (tier) LEFT JOIN banca b USING (tier) LEFT JOIN em_mesa e USING (tier)
)
SELECT tier AS sala, maos, volume_bots, resultado_bots,
       round(100.0 * resultado_bots / NULLIF(volume_bots, 0), 2) AS resultado_pct_do_volume,
       COALESCE(abs(resultado_bots::numeric / NULLIF(volume_bots, 0)) <= 0.05, true) AS na_meta
FROM por_sala ORDER BY tier;

-- ---------------------------------------------------------------------------------------------------------------------
-- M5 · Mediana de saldo, coorte D7 (acompanhar; sem alvo)
-- Coorte = contas criadas no mesmo dia UTC. Saldo D7 = wallets.balance no instante `created_at + cohort_age dias`,
-- reconstruído pelo ledger (balance_after da última linha até então; sem linha = 0). Só carteira: o stack em mesa naquele
-- instante não está no ledger. Só entram coortes que já completaram `cohort_age` dias, na janela de `window_days` dias.
-- Tendência de inflação = mediana subindo coorte a coorte sem a loja acompanhar (M2 baixo).
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== M5 · mediana de saldo da coorte D7 (acompanhar) =='
WITH coorte AS (
  SELECT u.id AS user_id, (u.created_at AT TIME ZONE 'UTC')::date AS cadastro, u.created_at + make_interval(days => :cohort_age) AS no_dia
  FROM users u
  WHERE u.created_at >= ((now() AT TIME ZONE 'UTC')::date - (:cohort_age + :window_days - 1))::timestamp AT TIME ZONE 'UTC'
    AND u.created_at + make_interval(days => :cohort_age) <= now()
), saldo AS (
  SELECT c.cadastro, c.user_id,
         COALESCE((SELECT l.balance_after FROM chip_ledger l
                    WHERE l.user_id = c.user_id AND l.created_at <= c.no_dia
                    ORDER BY l.created_at DESC, l.id DESC LIMIT 1), 0) AS saldo_d
  FROM coorte c
)
SELECT cadastro AS coorte, count(*) AS contas,
       percentile_cont(0.5) WITHIN GROUP (ORDER BY saldo_d)::bigint AS mediana,
       percentile_cont(0.25) WITHIN GROUP (ORDER BY saldo_d)::bigint AS p25,
       percentile_cont(0.75) WITHIN GROUP (ORDER BY saldo_d)::bigint AS p75
FROM saldo GROUP BY cadastro ORDER BY cadastro;

-- ---------------------------------------------------------------------------------------------------------------------
-- M6 · Compras líquidas / Faucet, janela de 7 dias (alvo <= 50%). Sem compra de teste (sandbox).
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== M6 · compras liquidas / faucet na janela (alvo <= 50%) =='
WITH led AS (
  SELECT l.reason, l.delta, COALESCE(p.is_test, false) AS teste
  FROM chip_ledger l LEFT JOIN purchases p ON l.ref_id = 'iap:' || p.id
  WHERE l.created_at >= ((now() AT TIME ZONE 'UTC')::date - (:window_days - 1))::timestamp AT TIME ZONE 'UTC'
), s AS (
  SELECT COALESCE(sum(delta) FILTER (WHERE NOT teste AND reason IN ('chip_purchase', 'purchase_refund_reversed', 'purchase_refund')), 0) AS compras,
         COALESCE(sum(delta) FILTER (WHERE reason IN ('signup_grant', 'daily_login', 'ad_reward')), 0) AS faucet FROM led
)
SELECT :window_days AS janela_dias, compras AS compras_liquidas, faucet, round(100.0 * compras / NULLIF(faucet, 0), 1) AS compras_sobre_faucet_pct,
       COALESCE(compras::numeric / NULLIF(faucet, 0) <= 0.50, compras <= 0) AS na_meta
FROM s;

-- ---------------------------------------------------------------------------------------------------------------------
-- M7 · Compras reembolsadas / compras, 30 dias (alvo <= 5%), e a receita bruta. O valor é o que a loja informou à api: serve de
-- acompanhamento; a contabilidade é o relatório da loja.
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== M7 · compras reembolsadas em 30 dias (alvo <= 5%) =='
SELECT count(*) AS compras, count(*) FILTER (WHERE state IN ('refunding', 'refunded')) AS reembolsadas,
       round(100.0 * count(*) FILTER (WHERE state IN ('refunding', 'refunded')) / NULLIF(count(*), 0), 1) AS reembolsadas_pct,
       round(COALESCE(sum(price_micros) FILTER (WHERE currency = 'BRL'), 0) / 1000000.0, 2) AS bruto_brl,
       COALESCE(count(*) FILTER (WHERE state IN ('refunding', 'refunded'))::numeric / NULLIF(count(*), 0) <= 0.05, true) AS na_meta
FROM purchases WHERE NOT is_test AND credited_at >= now() - interval '30 days';

-- ---------------------------------------------------------------------------------------------------------------------
-- M8 · Gasto do maior comprador e contas acima de R$ 500 em 30 dias (acompanhar; sem teto de gasto, 02 §8.2). Olhar a conta à mão.
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== M8 · maiores compradores em 30 dias (acompanhar) =='
WITH g AS (
  SELECT user_id, sum(price_micros) / 1000000.0 AS brl FROM purchases
   WHERE NOT is_test AND currency = 'BRL' AND user_id IS NOT NULL AND credited_at >= now() - interval '30 days' GROUP BY user_id
)
SELECT round(COALESCE(max(brl), 0), 2) AS maior_gasto_brl, (SELECT user_id FROM g ORDER BY brl DESC, user_id LIMIT 1) AS conta,
       count(*) FILTER (WHERE brl > 500) AS contas_acima_de_500 FROM g;

-- ---------------------------------------------------------------------------------------------------------------------
-- A1 · Auditoria de conservação em banco (INV-02 / P-103). Um SELECT só (um snapshot).
-- Fichas só entram no sistema por signup_grant, daily_login, ad_reward e admin_adjust comum (faucets) e só saem por
-- shop_purchase (ralo) e account_deleted (o saldo de uma conta excluída, 03 §3.8.6). A compra com dinheiro real entra por
-- chip_purchase e purchase_refund_reversed e sai por purchase_refund. Logo, em repouso:
--   Σ carteiras + Σ escrow + Σ bancas  =  Σ delta dos motivos acima
-- O admin_adjust DE MESA fica fora da soma (mesma conta do quadro D9 do ajuste manual): a ficha que ele devolve já entrou
-- antes. Assim a diferença volta a 0 depois do ajuste. Diferença ≠ 0 = -pendente_mesas quando ela está toda nas mesas
-- (rode o diagnóstico); mesa encerrada sem ajuste continua na diferença, porque a ficha segue faltando.
-- Mesa (table_buyin/table_cashout/crash_refund) é movimento interno e fica de fora; a banca só tem lançamentos internos.
-- Sem o shop_purchase na soma, toda compra aparece como "ficha perdida" (P-103). Em repouso = sem cash-out em voo; com
-- mesas ativas o escrow já está contado em Σ escrow, então a igualdade vale a qualquer momento (um snapshot só).
-- A versão de linha de comando, com mais colunas, é backend/tests/Limiar.LoadTest/sql/conservation.sql; as duas somam
-- os mesmos motivos. `ok` = false é bug crítico (regra de ouro 6).
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== A1 · conservacao de fichas (ok deve ser true) =='
WITH s AS (
  SELECT
    (SELECT COALESCE(sum(balance), 0) FROM wallets)::bigint AS carteiras,
    (SELECT COALESCE(sum(stack), 0) FROM table_escrow)::bigint AS escrow,
    (SELECT COALESCE(sum(balance), 0) FROM house_accounts)::bigint AS bancas,
    (SELECT COALESCE(sum(delta) FILTER (WHERE reason = 'signup_grant'), 0)
          + COALESCE(sum(delta) FILTER (WHERE reason = 'daily_login'), 0)
          + COALESCE(sum(delta) FILTER (WHERE reason = 'ad_reward'), 0)
          + COALESCE(sum(delta) FILTER (WHERE reason = 'admin_adjust'
              AND NOT EXISTS (SELECT 1 FROM wallet_operations o WHERE o.table_id = chip_ledger.ref_id)), 0)
       FROM chip_ledger)::bigint AS faucets,
    (SELECT COALESCE(sum(l.delta), 0) FROM chip_ledger l WHERE l.reason = 'admin_adjust'
       AND EXISTS (SELECT 1 FROM wallet_operations o WHERE o.table_id = l.ref_id))::bigint AS ajuste_de_mesa,
    (SELECT COALESCE(-sum(delta), 0) FROM chip_ledger WHERE reason IN ('table_buyin', 'table_cashout', 'crash_refund'))::bigint
  + (SELECT COALESCE(-sum(delta), 0) FROM house_ledger)::bigint
  - (SELECT COALESCE(sum(stack), 0) FROM table_escrow)::bigint AS diferenca_mesas,
    (SELECT COALESCE(-sum(delta), 0) FROM chip_ledger WHERE reason = 'shop_purchase')::bigint AS ralo_loja,
    (SELECT COALESCE(-sum(delta), 0) FROM chip_ledger WHERE reason = 'account_deleted')::bigint AS contas_excluidas,
    (SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE reason IN ('chip_purchase', 'purchase_refund_reversed', 'purchase_refund'))::bigint AS compras,
    (SELECT count(*) FROM wallets w
       WHERE w.balance <> COALESCE((SELECT sum(l.delta) FROM chip_ledger l WHERE l.user_id = w.user_id), 0))::bigint AS carteira_divergente,
    (SELECT count(*) FROM house_accounts h
       WHERE h.balance <> COALESCE((SELECT sum(l.delta) FROM house_ledger l WHERE l.tier = h.tier), 0))::bigint AS banca_divergente
)
SELECT carteiras, escrow, bancas, carteiras + escrow + bancas AS sistema,
       faucets, compras, ralo_loja, contas_excluidas, faucets + compras - ralo_loja - contas_excluidas AS esperado,
       (carteiras + escrow + bancas) - (faucets + compras - ralo_loja - contas_excluidas) AS diferenca,
       ajuste_de_mesa, diferenca_mesas - ajuste_de_mesa AS pendente_mesas,
       carteira_divergente, banca_divergente,
       (carteiras + escrow + bancas) = (faucets + compras - ralo_loja - contas_excluidas) AND carteira_divergente = 0 AND banca_divergente = 0 AS ok
FROM s;

-- Quebra por motivo (quem alimenta e quem drena), para o painel e para investigar uma diferença.
SELECT reason AS motivo,
       CASE WHEN reason IN ('signup_grant', 'daily_login', 'ad_reward') THEN 'faucet (02 §1)'
            WHEN reason = 'shop_purchase' THEN 'ralo (02 §4)'
            WHEN reason = 'admin_adjust' THEN 'ajuste manual'
            WHEN reason = 'account_deleted' THEN 'conta excluida (03 §3.8.6)'
            WHEN reason IN ('chip_purchase', 'purchase_refund', 'purchase_refund_reversed') THEN 'compra com dinheiro (02 §8)'
            ELSE 'movimento interno de mesa' END AS classe,
       count(*) AS lancamentos, sum(delta) AS delta_total
FROM chip_ledger GROUP BY reason ORDER BY reason;

-- ---------------------------------------------------------------------------------------------------------------------
-- A2 · Fonte de fichas fora de 02 §1 (deve voltar vazio)
-- Crédito em carteira só pode ter origem em faucet (signup_grant, daily_login, ad_reward) ou em devolução de mesa
-- (table_cashout, crash_refund) ou na compra (chip_purchase, purchase_refund_reversed). admin_adjust positivo é permitido, mas aparece aqui para revisão do Orquestrador/Security.
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== A2 · creditos fora das fontes de 02 (esperado: nenhuma linha) =='
SELECT reason AS motivo, count(*) AS lancamentos, sum(delta) AS total
FROM chip_ledger
WHERE delta > 0 AND reason NOT IN ('signup_grant', 'daily_login', 'ad_reward', 'table_cashout', 'crash_refund', 'chip_purchase', 'purchase_refund_reversed')
GROUP BY reason;

-- ---------------------------------------------------------------------------------------------------------------------
-- A3 · Tetos de 02 §3 por conta e dia UTC (deve voltar vazio; o banco já barra via UNIQUE/CHECK, aqui é a prova no ledger)
-- login <= 1 por dia, anúncios <= 3 por dia e <= 3 x recompensa. Recompensa por anúncio: ads.rewardAmount (300).
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== A3 · contas acima dos tetos diarios (esperado: nenhuma linha) =='
SELECT user_id, (created_at AT TIME ZONE 'UTC')::date AS dia,
       count(*) FILTER (WHERE reason = 'daily_login') AS logins,
       count(*) FILTER (WHERE reason = 'ad_reward') AS anuncios,
       sum(delta) FILTER (WHERE reason = 'ad_reward') AS fichas_anuncio
FROM chip_ledger
WHERE reason IN ('daily_login', 'ad_reward')
GROUP BY user_id, (created_at AT TIME ZONE 'UTC')::date
HAVING count(*) FILTER (WHERE reason = 'daily_login') > 1
    OR count(*) FILTER (WHERE reason = 'ad_reward') > 3
ORDER BY dia DESC, user_id;

-- ---------------------------------------------------------------------------------------------------------------------
-- A4 · Compras x ledger (03 §3.9.15; deve voltar vazio)
--   lancamentos: Σ do ledger da conta da compra com ref_id = iap:<id> tem de ser as fichas creditadas - o que já foi retirado
--   troca:       na conta errada de um crédito manual trocado (P-662), a mesma soma tem de ser o que ela ainda deve
--   outra conta: nenhuma outra conta pode ter ficado com ficha da compra. A excluída só fica fora se a compra já trocou de conta ou a perdeu
--                (o saldo dela saiu do jogo com a dívida); sem troca, lançamento em conta alheia é erro mesmo depois da exclusão
--   divida:      conta com dívida de fichas, de reembolso ou de troca, não pode ter saldo
-- Compra de conta excluída fica fora: a conta saiu dela, e o ledger não muda.
-- ---------------------------------------------------------------------------------------------------------------------
\echo '== A4 · compras que nao batem com o ledger, ou divida com saldo (esperado: nenhuma linha) =='
SELECT 'lancamentos' AS problema, p.id AS compra, p.user_id,
       (CASE WHEN p.credited_at IS NULL THEN 0 ELSE p.chips END) - p.refund_debited AS esperado,
       (SELECT COALESCE(sum(l.delta), 0) FROM chip_ledger l WHERE l.ref_id = 'iap:' || p.id AND l.user_id = p.user_id) AS no_ledger
FROM purchases p
WHERE p.user_id IS NOT NULL
  AND (CASE WHEN p.credited_at IS NULL THEN 0 ELSE p.chips END) - p.refund_debited <> (SELECT COALESCE(sum(l.delta), 0) FROM chip_ledger l WHERE l.ref_id = 'iap:' || p.id AND l.user_id = p.user_id)
UNION ALL
SELECT 'troca', p.id, p.swapped_from, p.swap_debt, (SELECT COALESCE(sum(l.delta), 0) FROM chip_ledger l WHERE l.ref_id = 'iap:' || p.id AND l.user_id = p.swapped_from)
FROM purchases p
WHERE p.swapped_from IS NOT NULL
  AND p.swap_debt <> (SELECT COALESCE(sum(l.delta), 0) FROM chip_ledger l WHERE l.ref_id = 'iap:' || p.id AND l.user_id = p.swapped_from)
UNION ALL
SELECT 'outra conta', p.id, l.user_id, 0, sum(l.delta)
FROM purchases p JOIN chip_ledger l ON l.ref_id = 'iap:' || p.id JOIN users u ON u.id = l.user_id
  AND (u.status <> 'deleted' OR (p.swap_count = 0 AND p.user_id IS NOT NULL))
WHERE l.user_id IS DISTINCT FROM p.user_id AND l.user_id IS DISTINCT FROM p.swapped_from
GROUP BY p.id, l.user_id HAVING sum(l.delta) <> 0
UNION ALL
SELECT 'divida', NULL, w.user_id, 0, w.balance FROM wallets w
WHERE w.balance > 0 AND EXISTS (SELECT 1 FROM purchases p WHERE (p.user_id = w.user_id AND p.debt > 0) OR (p.swapped_from = w.user_id AND p.swap_debt > 0));
