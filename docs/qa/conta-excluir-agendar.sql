-- Agenda a exclusão de UMA conta pedida pela web, ou desfaz o agendamento (docs/03 §3.8.6). Antes: conta-excluir-achar.sql.
-- Não apaga nada: a api exclui quando a espera vence. Papel: limiar_app.
--
--   -v conta=<uuid>  -v prova=<codigo|tema|recibo|mes-e-loja>  -v confirmar=SIM (sem isto: ensaio)
--   -v conta=<uuid>  -v desfazer=SIM  -v confirmar=SIM          (o dono escreveu desistindo)
--
-- Espera: 7 dias com o código, um tema comprado ou um recibo; 30 dias com só o mês e a loja, que são fáceis de chutar.
-- Na espera, quem abre o app vê o aviso, com Cancelar e Excluir agora. Sem o código, o pedido CAI no vencimento se a conta foi usada.
-- Conta suspensa não tem essas duas proteções: sem o código, sai um AVISO. Com contestação aberta, não agende (SEC-R240-01).
\set ON_ERROR_STOP on
\pset null '-'
\pset footer off
\if :{?conta} \else \set conta '' \endif
\if :{?prova} \else \set prova '' \endif
\if :{?desfazer} \else \set desfazer '' \endif
\if :{?confirmar} \else \set confirmar '' \endif
SELECT :'confirmar' = 'SIM' AS gravar \gset

BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '30s';
SELECT set_config('limiar.conta', :'conta', true), set_config('limiar.prova', :'prova', true), set_config('limiar.desfazer', :'desfazer', true) \g /dev/null

DO $agendar$
DECLARE v_conta uuid; v_prova text := current_setting('limiar.prova'); v_r text;
BEGIN
  IF current_setting('limiar.conta') !~ '^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$' THEN
    RAISE EXCEPTION 'RECUSADO: -v conta tem de ser o uuid da conta'; END IF;
  v_conta := current_setting('limiar.conta')::uuid;
  IF current_setting('limiar.desfazer') = 'SIM' THEN
    IF NOT limiar_cancel_deletion(v_conta) THEN RAISE EXCEPTION 'RECUSADO: nao ha exclusao agendada para a conta %', v_conta; END IF;
    RAISE NOTICE 'DESFEITO: a conta % segue normal', v_conta;
    RETURN;
  END IF;
  IF v_prova NOT IN ('codigo', 'tema', 'recibo', 'mes-e-loja') THEN
    RAISE EXCEPTION 'RECUSADO: -v prova e codigo, tema, recibo ou mes-e-loja'; END IF;
  -- SEC-R240-01: conta suspensa não abre o app, então nada segura o pedido de um terceiro durante a contestação.
  IF v_prova <> 'codigo' AND EXISTS (SELECT 1 FROM users WHERE id = v_conta AND status = 'banned') THEN
    RAISE NOTICE 'AVISO: conta SUSPENSA e pedido sem o codigo. Com contestacao aberta, NAO agende: a exclusao apagaria a conta no meio dela. Se a contestacao chegar depois, desfaca com -v desfazer=SIM';
  END IF;
  v_r := limiar_request_deletion(v_conta, 'web', CASE v_prova WHEN 'mes-e-loja' THEN interval '720 hours' ELSE interval '168 hours' END, v_prova = 'codigo');
  CASE v_r
    WHEN 'scheduled' THEN RAISE NOTICE 'AGENDADA: conta %', v_conta;
    WHEN 'already_scheduled' THEN RAISE NOTICE 'JA AGENDADA: nada mudou agora';
    WHEN 'unknown' THEN RAISE EXCEPTION 'RECUSADO: nao existe a conta %', v_conta;
    ELSE RAISE EXCEPTION 'RECUSADO: a conta ja esta com status %', v_r;
  END CASE;
END
$agendar$;

\echo '== depois (dentro da transacao) =='
SELECT id AS conta, status, deletion_opened_at AS pedida_em, deletion_scheduled_at AS vence_em, deletion_by_code AS com_codigo
FROM users WHERE id = :'conta'::uuid;

\if :gravar
COMMIT;
\echo 'GRAVADO (se saiu JA AGENDADA acima, ja estava).'
\else
ROLLBACK;
\echo 'ENSAIO: nada foi gravado. Se o resultado acima esta certo, repita o comando com -v confirmar=SIM'
\endif
