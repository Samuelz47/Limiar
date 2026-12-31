part of 'private_room.dart';

class _Options extends ConsumerStatefulWidget {
  const _Options();
  @override
  ConsumerState<_Options> createState() => _OptionsState();
}

class _OptionsState extends ConsumerState<_Options> {
  PushStore get store => ref.read(pushStoreProvider.notifier);
  String? message;
  @override
  void initState() {
    super.initState();
    scheduleMicrotask(() {
      if (mounted) unawaited(store.loadPreferences());
    });
  }

  Future<void> save(PushPreferences value, {bool device = false}) async {
    setState(() => message = null);
    if (device && value.invitesEnabled && !await store.enable()) {
      if (mounted) {
        setState(
          () => message = 'Não foi possível ativar os avisos neste aparelho.',
        );
      }
      return;
    }
    if (!mounted) return;
    final ok = await store.setPreferences(value);
    if (mounted) {
      setState(() => message = ok ? 'Opções salvas.' : kActionFailed);
    }
  }

  @override
  Widget build(BuildContext context) {
    final s = ref.watch(pushStoreProvider);
    final p = s.preferences?.value;
    if (p == null) {
      if (s.preferences?.hasError ?? false) {
        return Column(
          children: [
            _textPanel('Avisos indisponíveis.'),
            StoneButton(label: 'Tentar de novo', onTap: store.loadPreferences),
          ],
        );
      }
      return _textPanel('Carregando...');
    }
    return _panel([
      _text('Convites', gold: true),
      _text(
        'Se você permitir, o celular avisará quando um amigo chamar. Os convites também ficam em Amigos.',
      ),
      _check(
        'Avisar de convites',
        p.invitesEnabled,
        s.busy
            ? null
            : () => save(
                PushPreferences(
                  invitesEnabled: !p.invitesEnabled,
                  showNickname: p.showNickname,
                ),
                device: true,
              ),
      ),
      if (p.invitesEnabled &&
          !s.registered &&
          s.permission != PushPermission.denied)
        StoneButton(
          label: 'Ativar neste aparelho',
          onTap: s.busy ? null : () => save(p, device: true),
        ),
      if (s.permission == PushPermission.denied)
        StoneButton(
          label: 'Abrir ajustes do aparelho',
          onTap: store.openSettings,
        ),
      _check(
        'Esconder o nick na notificação',
        !p.showNickname,
        s.busy
            ? null
            : () => save(
                PushPreferences(
                  invitesEnabled: p.invitesEnabled,
                  showNickname: !p.showNickname,
                ),
              ),
      ),
      if (message != null) Semantics(liveRegion: true, child: _text(message!)),
    ]);
  }
}
