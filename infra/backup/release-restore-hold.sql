-- Miolo do release-restore-hold.sh (P-572, 03 §3.8.6). Papel: limiar_owner.
BEGIN;
SELECT set_config('limiar.kind', :'kind', true), set_config('limiar.checked', :'checked', true), set_config('limiar.forced', :'forced', true),
       set_config('limiar.operator', :'operator', true), set_config('limiar.reason', :'reason', true) \g /dev/null
DO $liberar$
DECLARE
  v server_heartbeat%ROWTYPE;
  v_kind text := current_setting('limiar.kind');
  v_forced boolean := current_setting('limiar.forced')::boolean;
  v_last timestamptz;
BEGIN
  IF current_user <> 'limiar_owner' THEN RAISE EXCEPTION 'RECUSADO: rode como limiar_owner'; END IF;
  SELECT * INTO v FROM server_heartbeat FOR UPDATE;
  IF limiar_restore_hold() IS NULL THEN RAISE EXCEPTION 'RECUSADO: a trava ja esta aberta'; END IF;
  IF v_kind = 'restaurado' AND v_forced AND v.reapplied_at IS NULL THEN
    -- Sem lista nenhuma (o .sh confere aqui e no destino). Sem a marca, vale a ultima atividade.
    v_last := COALESCE(v.beat_at, greatest((SELECT max(last_seen_at) FROM users WHERE status <> 'deleted'), (SELECT max(created_at) FROM chip_ledger)));
    IF v_last IS NULL OR v_last < now() - interval '40 days' THEN
      RAISE EXCEPTION 'RECUSADO: a ultima atividade deste banco e de %, ha mais de 40 dias. Copia tao antiga nao se restaura. Pare e fale com o Security', COALESCE(v_last::text, 'data desconhecida');
    END IF;
  ELSIF v_kind = 'restaurado' THEN
    IF v.reapplied_at IS NULL OR v.reapplied_list_at IS NULL THEN
      RAISE EXCEPTION 'RECUSADO: a lista de exclusoes ainda nao foi reaplicada neste banco. Rode reapply-deletions.sh com --confirmar antes';
    END IF;
    -- A propria copia pode ter sido tirada entre uma reaplicacao e a batida seguinte.
    IF v.reapplied_at < now() - interval '24 hours' THEN
      RAISE EXCEPTION 'RECUSADO: a ultima reaplicacao e de %, ha mais de 24 horas, e pode ter vindo na copia. Rode reapply-deletions.sh com --confirmar de novo', v.reapplied_at;
    END IF;
    IF v.reapplied_list_at < v.beat_at AND NOT v_forced THEN
      RAISE EXCEPTION 'RECUSADO: a lista reaplicada (%) e anterior a ultima batida deste banco (%): nao traz ninguem que excluiu a conta depois da copia. Reaplique uma lista mais nova. Se nao existe nenhuma, repita com --sem-lista-mais-nova', v.reapplied_list_at, v.beat_at;
    END IF;
  ELSIF v.beat_at IS NULL OR v.beat_at < now() - interval '40 days' THEN
    RAISE EXCEPTION 'RECUSADO: a ultima batida e de %, ha mais de 40 dias. Copia tao antiga nao se restaura, porque a lista nao a cobre. Se a api ficou mesmo desligada esse tempo todo, pare e fale com o Security', COALESCE(v.beat_at::text, 'data desconhecida');
  END IF;
  INSERT INTO restore_releases (kind, previous_beat, reapplied_at, reapplied_list_at, lists_checked, forced, operator, reason)
  VALUES (v_kind, v.beat_at, v.reapplied_at, v.reapplied_list_at, current_setting('limiar.checked')::boolean, v_forced,
          current_setting('limiar.operator'), current_setting('limiar.reason'));
  -- A reaplicação sai da marca: a liberação vale uma vez.
  INSERT INTO server_heartbeat (beat_at) VALUES (now())
      ON CONFLICT (id) DO UPDATE SET beat_at = excluded.beat_at, reapplied_at = NULL, reapplied_list_at = NULL;
END
$liberar$;
COMMIT;
