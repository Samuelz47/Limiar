-- Miolo do reapply-deletions.sh, que abre a transação, cria e carrega a tabela `lista` (id, pedida), define `gerada` (a data da lista) e decide entre COMMIT e
-- ROLLBACK. Papel: limiar_owner. Usa as mesmas funções da exclusão comum (03 §5.1), com a data original do pedido.
\pset null '-'
\pset footer off

-- Proteção do roteiro: nunca restaurar cópia com mais de 40 dias, porque a lista só cobre 40.
DO $idade$
DECLARE v_ultimo timestamptz;
BEGIN
  IF current_user <> 'limiar_owner' THEN RAISE EXCEPTION 'RECUSADO: rode como limiar_owner'; END IF;
  SELECT greatest((SELECT max(last_seen_at) FROM users WHERE status <> 'deleted'), (SELECT max(created_at) FROM chip_ledger)) INTO v_ultimo;
  IF v_ultimo < now() - interval '40 days' THEN
    RAISE EXCEPTION 'RECUSADO: a ultima atividade deste banco e de %, ha mais de 40 dias. Copia tao antiga nao se restaura: a lista nao cobre quem excluiu a conta antes disso', v_ultimo;
  END IF;
END
$idade$;

-- `suspeita`: a conta foi usada ou criada depois do "pedido". Num backup anterior à exclusão isso não acontece: não é aplicada.
CREATE TEMP TABLE plano ON COMMIT DROP AS
SELECT l.id, l.pedida, u.status, u.created_at AS criada, u.last_seen_at AS vista, w.balance AS saldo,
       (SELECT e.stack FROM table_escrow e WHERE e.user_id = l.id) AS em_mesa,
       CASE WHEN l.pedida > now() + interval '5 minutes' THEN 'suspeita'
            WHEN u.id IS NULL THEN 'fora do backup'
            WHEN u.status = 'deleted' THEN 'ja excluida'
            WHEN u.status = 'deleting' THEN 'excluir'
            WHEN u.created_at > l.pedida + interval '1 second' OR u.last_seen_at > l.pedida + interval '1 second' THEN 'suspeita'
            ELSE 'excluir' END AS acao
  FROM lista l LEFT JOIN users u ON u.id = l.id LEFT JOIN wallets w ON w.user_id = l.id;

\echo '== contas que o backup trouxe de volta (acao: excluir) e as que pedem conferencia (suspeita) =='
SELECT id AS conta, pedida, acao, status, criada, vista, saldo, em_mesa FROM plano WHERE acao IN ('excluir', 'suspeita') ORDER BY acao DESC, pedida;

-- Compra de fichas (03 §5.2, P-622): o banco voltou no tempo e o dinheiro não. A venda só religa depois de o PO refazer os comandos dele
-- (lista compras-<data>.csv, conferida com os comprovantes) e rodar `compra conferir --dias 90`.
UPDATE purchase_settings SET sales_enabled = false, sandbox_until = NULL, updated_at = now();
\echo '== venda de fichas DESLIGADA: refaca os comandos de compra, confira com as lojas e so entao religue (infra/README.md) =='

-- Trava de restauração (P-572): só com isto o release-restore-hold.sh aceita `restaurado`. A batida seguinte da api limpa a marca. Fica a
-- lista mais nova já reaplicada neste banco. Banco com contas e sem a marca ganha uma, velha (a última atividade), para continuar preso.
INSERT INTO server_heartbeat AS h (beat_at, reapplied_at, reapplied_list_at)
SELECT least(COALESCE(greatest((SELECT max(last_seen_at) FROM users WHERE status <> 'deleted'), (SELECT max(created_at) FROM chip_ledger)), 'epoch'),
             now() - interval '2 hours'), now(), :'gerada'::timestamptz
    ON CONFLICT (id) DO UPDATE SET reapplied_at = excluded.reapplied_at, reapplied_list_at = greatest(h.reapplied_list_at, excluded.reapplied_list_at);

DO $reaplicar$
DECLARE v record; v_feitas int := 0; v_mesa int := 0; v_fora int := 0;
BEGIN
  FOR v IN SELECT * FROM plano ORDER BY id LOOP
    IF v.acao = 'excluir' THEN
      IF v.status <> 'deleting' THEN PERFORM limiar_request_deletion(v.id, 'app', NULL, NULL); END IF;
      UPDATE users SET deletion_requested_at = v.pedida WHERE id = v.id;
      IF limiar_finalize_deletion(v.id) = 'deleted' THEN v_feitas := v_feitas + 1; ELSE v_mesa := v_mesa + 1; END IF;
    ELSIF v.acao = 'fora do backup' THEN
      -- Criada e excluída depois do dump. A linha vazia mantém o id nas próximas listas: outra restauração pode trazê-la.
      INSERT INTO users (id, display_name, status, created_at, last_seen_at, deletion_source, deletion_requested_at, deleted_at)
      VALUES (v.id, 'Conta excluída', 'deleted', v.pedida, v.pedida, 'app', v.pedida, now());
      v_fora := v_fora + 1;
    END IF;
  END LOOP;
  RAISE NOTICE 'excluidas de novo: %; em mesa, a api termina: %; fora do backup: %; ja excluidas: %; SUSPEITAS, nao aplicadas: %',
    v_feitas, v_mesa, v_fora, (SELECT count(*) FROM plano WHERE acao = 'ja excluida'), (SELECT count(*) FROM plano WHERE acao = 'suspeita');
END
$reaplicar$;
