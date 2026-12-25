-- Ajuste manual de fichas de UMA conta por UMA mesa encerrada (P-152, alertas 4401 e 4404).
-- Roteiro (leia antes): docs/release/ajuste-manual-de-fichas.md. Diagnóstico: ajuste-manual-diagnostico.sql.
--
--   -v mesa=<id>  -v conta=<uuid>  -v valor=<inteiro>   positivo credita; negativo debita
--   -v alerta=<4401|4404|consulta>  -v operador=<quem>  -v motivo='<10 a 500 caracteres, sem dado pessoal>'
--   -v n=<1..99>          1 por padrão; outro número só para um SEGUNDO ajuste da mesma conta na mesma mesa
--   -v confirmar=SIM      grava. Sem isto é ENSAIO: faz tudo, mostra o depois e desfaz (ROLLBACK)
--
-- Papel: limiar_app. Uma transação só: wallets.balance + chip_ledger(admin_adjust) + registro em security_flags.
-- Chave: adjust:{mesa}:{conta}:{n}. Repetir o mesmo comando não ajusta de novo.
-- Recusa (nada é gravado): mesa com escrow; conta que nunca comprou ficha na mesa; valor maior que o pendente ou de sinal
-- contrário; saldo que ficaria negativo; carteira que não bate com o ledger dela; chave já usada com outro valor ou desfeita.
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?mesa} \else \set mesa '' \endif
\if :{?conta} \else \set conta '' \endif
\if :{?valor} \else \set valor '' \endif
\if :{?alerta} \else \set alerta '' \endif
\if :{?operador} \else \set operador '' \endif
\if :{?motivo} \else \set motivo '' \endif
\if :{?n} \else \set n 1 \endif
\if :{?confirmar} \else \set confirmar '' \endif
SELECT :'confirmar' = 'SIM' AS gravar \gset

BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '30s';
SELECT set_config('limiar.mesa', :'mesa', true), set_config('limiar.conta', :'conta', true),
       set_config('limiar.valor', :'valor', true), set_config('limiar.alerta', :'alerta', true),
       set_config('limiar.operador', :'operador', true), set_config('limiar.motivo', :'motivo', true),
       set_config('limiar.n', :'n', true) \g /dev/null

DO $ajuste$
DECLARE
  v_mesa     text := current_setting('limiar.mesa');
  v_alerta   text := current_setting('limiar.alerta');
  v_operador text := btrim(current_setting('limiar.operador'));
  v_motivo   text := btrim(current_setting('limiar.motivo'));
  v_conta    uuid;
  v_valor    bigint;
  v_n        int;
  v_chave    text;
  v_feito    chip_ledger%ROWTYPE;
  v_antes    bigint;  -- pendente da mesa antes
  v_saldo    bigint;
  v_soma     numeric;
  v_abate    bigint := 0;  -- quanto do crédito foi para a dívida de um reembolso
BEGIN
  IF v_mesa = '' THEN RAISE EXCEPTION 'RECUSADO: falta -v mesa=<id>'; END IF;
  IF current_setting('limiar.conta') !~ '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$' THEN
    RAISE EXCEPTION 'RECUSADO: -v conta tem de ser o uuid da conta'; END IF;
  IF current_setting('limiar.valor') !~ '^-?[0-9]{1,15}$' OR current_setting('limiar.valor')::bigint = 0 THEN
    RAISE EXCEPTION 'RECUSADO: -v valor tem de ser um inteiro diferente de 0'; END IF;
  IF current_setting('limiar.n') !~ '^[1-9][0-9]?$' THEN RAISE EXCEPTION 'RECUSADO: -v n vai de 1 a 99'; END IF;
  IF v_alerta NOT IN ('4401', '4404', 'consulta') THEN RAISE EXCEPTION 'RECUSADO: -v alerta e 4401, 4404 ou consulta'; END IF;
  IF length(v_operador) NOT BETWEEN 2 AND 40 THEN RAISE EXCEPTION 'RECUSADO: falta -v operador (2 a 40 caracteres)'; END IF;
  IF length(v_motivo) NOT BETWEEN 10 AND 500 THEN RAISE EXCEPTION 'RECUSADO: -v motivo tem de ter de 10 a 500 caracteres'; END IF;
  v_conta := current_setting('limiar.conta')::uuid;
  v_valor := current_setting('limiar.valor')::bigint;
  v_n     := current_setting('limiar.n')::int;
  v_chave := format('adjust:%s:%s:%s', v_mesa, v_conta, v_n);

  -- Um ajuste por mesa de cada vez: dois operadores não gastam o mesmo pendente.
  PERFORM pg_advisory_xact_lock(hashtextextended('adjust:' || v_mesa, 0));

  SELECT * INTO v_feito FROM chip_ledger WHERE idempotency_key = v_chave;
  IF FOUND THEN
    IF v_feito.user_id <> v_conta OR v_feito.delta <> v_valor OR v_feito.ref_id IS DISTINCT FROM v_mesa OR v_feito.reason <> 'admin_adjust' THEN
      RAISE EXCEPTION 'RECUSADO: a chave % ja existe com outro conteudo (valor %)', v_chave, v_feito.delta; END IF;
    IF EXISTS (SELECT 1 FROM chip_ledger WHERE idempotency_key = 'revert:' || v_chave) THEN
      RAISE EXCEPTION 'RECUSADO: o ajuste % ja foi desfeito; para lancar outro, use -v n=%', v_chave, v_n + 1; END IF;
    RAISE NOTICE 'JA APLICADO em %: nada mudou agora (chave %)', v_feito.created_at, v_chave;
    RETURN;
  END IF;

  IF NOT EXISTS (SELECT 1 FROM wallet_operations WHERE table_id = v_mesa) THEN
    RAISE EXCEPTION 'RECUSADO: mesa % desconhecida', v_mesa; END IF;
  IF EXISTS (SELECT 1 FROM table_escrow WHERE table_id = v_mesa) THEN
    RAISE EXCEPTION 'RECUSADO: a mesa % ainda tem escrow; o servidor ainda vai devolve-lo. Espere e refaca o diagnostico', v_mesa; END IF;
  IF NOT EXISTS (SELECT 1 FROM wallet_operations WHERE table_id = v_mesa AND user_id = v_conta) THEN
    RAISE EXCEPTION 'RECUSADO: a conta % nunca teve operacao na mesa %', v_conta, v_mesa; END IF;

  SELECT (SELECT COALESCE(-sum(delta), 0) FROM chip_ledger
           WHERE ref_id = v_mesa AND reason IN ('table_buyin', 'table_cashout', 'crash_refund'))
       + (SELECT COALESCE(-sum(delta), 0) FROM house_ledger WHERE ref_id = v_mesa)
       - (SELECT COALESCE(sum(stack), 0) FROM table_escrow WHERE table_id = v_mesa)
       - (SELECT COALESCE(sum(delta), 0) FROM chip_ledger WHERE ref_id = v_mesa AND reason = 'admin_adjust')
    INTO v_antes;
  IF v_antes = 0 THEN RAISE EXCEPTION 'RECUSADO: a mesa % nao tem pendente; nada a ajustar', v_mesa; END IF;
  IF sign(v_valor) <> sign(v_antes) OR abs(v_valor) > abs(v_antes) THEN
    RAISE EXCEPTION 'RECUSADO: valor % nao cabe no pendente % da mesa', v_valor, v_antes; END IF;

  -- A mesma trava que o servidor toma antes de mexer nesta carteira.
  SELECT balance INTO v_saldo FROM wallets WHERE user_id = v_conta FOR UPDATE;
  IF NOT FOUND THEN RAISE EXCEPTION 'RECUSADO: a conta % nao tem carteira', v_conta; END IF;
  SELECT COALESCE(sum(delta), 0) INTO v_soma FROM chip_ledger WHERE user_id = v_conta;
  IF v_soma <> v_saldo THEN
    RAISE EXCEPTION 'RECUSADO: a carteira (%) nao bate com o ledger dela (%); e outro bug, chame o Security', v_saldo, v_soma; END IF;
  IF v_saldo + v_valor < 0 THEN
    RAISE EXCEPTION 'RECUSADO: saldo % com ajuste % ficaria negativo', v_saldo, v_valor; END IF;

  UPDATE wallets SET balance = balance + v_valor, updated_at = now() WHERE user_id = v_conta RETURNING balance INTO v_saldo;
  INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key)
  VALUES (v_conta, v_valor, v_saldo, 'admin_adjust', v_mesa, v_chave);
  -- Conta com fichas a devolver de um reembolso (02 §8.6.2): o crédito abate a dívida primeiro, como todo crédito.
  IF v_valor > 0 THEN
    v_abate := v_saldo;
    v_saldo := limiar_settle_chip_debt(v_conta, v_chave);
    v_abate := v_abate - v_saldo;
  END IF;
  INSERT INTO security_flags (user_id, kind, details)
  VALUES (v_conta, 'manual_adjust', jsonb_build_object('subject', v_chave, 'acao', 'ajustar', 'chave', v_chave, 'mesa', v_mesa,
    'valor', v_valor, 'pendente_antes', v_antes, 'pendente_depois', v_antes - v_valor, 'alerta', v_alerta,
    'operador', v_operador, 'motivo', v_motivo, 'papel', current_user));
  RAISE NOTICE 'AJUSTE %: conta %, valor %, saldo % -> %; pendente da mesa % -> %',
    v_chave, v_conta, v_valor, v_saldo + v_abate - v_valor, v_saldo, v_antes, v_antes - v_valor;
  IF v_abate > 0 THEN RAISE NOTICE 'DIVIDA: % fichas do credito abateram um reembolso de compra', v_abate; END IF;
END
$ajuste$;

\echo '== depois (dentro da transacao) =='
SELECT l.user_id AS conta, l.delta AS valor, w.balance AS saldo,
       w.balance = (SELECT sum(x.delta) FROM chip_ledger x WHERE x.user_id = w.user_id) AS carteira_ok, l.idempotency_key AS chave
FROM chip_ledger l JOIN wallets w USING (user_id)
WHERE l.ref_id = :'mesa' AND l.reason = 'admin_adjust' ORDER BY l.id;

\if :gravar
COMMIT;
\echo 'GRAVADO (se saiu JA APLICADO acima, ja estava). Rode o diagnostico da mesa outra vez.'
\else
ROLLBACK;
\echo 'ENSAIO: nada foi gravado. Se o resultado acima esta certo, repita o comando com -v confirmar=SIM'
\endif
