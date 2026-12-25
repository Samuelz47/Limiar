-- Miolo do release-restore-hold.sh (P-572, 03 §3.8.6). Papel: limiar_owner.
BEGIN;
SELECT set_config('limiar.kind', :'kind', true), set_config('limiar.checked', :'checked', true),
       set_config('limiar.operator', :'operator', true), set_config('limiar.reason', :'reason', true) \g /dev/null
DO $liberar$
DECLARE v server_heartbeat%ROWTYPE; v_kind text := current_setting('limiar.kind');
BEGIN
  IF current_user <> 'limiar_owner' THEN RAISE EXCEPTION 'RECUSADO: rode como limiar_owner'; END IF;
  SELECT * INTO v FROM server_heartbeat FOR UPDATE;
  IF limiar_restore_hold() IS NULL THEN RAISE EXCEPTION 'RECUSADO: a trava ja esta aberta'; END IF;
  IF v_kind = 'restaurado' AND v.reapplied_at IS NULL THEN
    RAISE EXCEPTION 'RECUSADO: a lista de exclusoes ainda nao foi reaplicada neste banco. Rode reapply-deletions.sh com --confirmar antes';
  END IF;
  INSERT INTO restore_releases (kind, previous_beat, reapplied_at, lists_checked, operator, reason)
  VALUES (v_kind, v.beat_at, v.reapplied_at, v_kind = 'parada' AND current_setting('limiar.checked')::boolean,
          current_setting('limiar.operator'), current_setting('limiar.reason'));
  -- reapplied_at sai: a liberação vale uma vez.
  INSERT INTO server_heartbeat (beat_at) VALUES (now()) ON CONFLICT (id) DO UPDATE SET beat_at = excluded.beat_at, reapplied_at = NULL;
END
$liberar$;
COMMIT;
