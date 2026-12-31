import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../app/theme/theme.dart';
import '../../core/share/share_sheet.dart';
import '../../core/social/social_api.dart';
import '../../core/social/social_invites.dart';
import '../../core/social/social_store.dart';
import '../friends/friends_parts.dart';
import '../friends/friends_texts.dart';
import '../lobby/clareira.dart';
import '../shop/clareira_kit.dart';
import 'profile_action.dart';

/// A consulta só começa ao abrir. Não usa o nome gerado nem o código da conta.
class ProfileShare extends StatefulWidget {
  const ProfileShare({super.key});

  @override
  State<ProfileShare> createState() => _ProfileShareState();
}

class _ProfileShareState extends State<ProfileShare> {
  bool _open = false;

  @override
  Widget build(BuildContext context) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: [
      ProfileAction(
        label: _open ? 'Fechar QR' : 'Compartilhar perfil',
        onTap: () {
          setState(() => _open = !_open);
          if (_open) {
            WidgetsBinding.instance.addPostFrameCallback((_) {
              if (mounted && _open) Scrollable.ensureVisible(context);
            });
          }
        },
      ),
      if (_open) const _FriendCode(),
    ],
  );
}

class _FriendCode extends ConsumerStatefulWidget {
  const _FriendCode();

  @override
  ConsumerState<_FriendCode> createState() => _FriendCodeState();
}

class _FriendCodeState extends ConsumerState<_FriendCode> {
  String? _message;
  bool _loading = true;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (mounted) _load();
    });
  }

  Future<void> _load() async {
    if (!_loading) setState(() => _loading = true);
    await ref.read(socialStoreProvider.notifier).load();
    if (mounted) setState(() => _loading = false);
  }

  Future<void> _copy(String value, String message) async {
    try {
      await Clipboard.setData(ClipboardData(text: value));
    } on PlatformException {
      message = kActionFailed;
    }
    if (mounted) setState(() => _message = message);
  }

  @override
  Widget build(BuildContext context) {
    final state = ref.watch(socialStoreProvider);
    final friends = state.friends;
    final error = friends?.error;
    final raw = friends?.value?.code;
    final code = raw == null ? null : formatFriendCode(raw);
    final link = raw == null
        ? null
        : ref.watch(socialServicesProvider)?.links.build(raw);
    return Padding(
      padding: const EdgeInsets.only(top: 12),
      child: ClareiraFrame(
        padding: const EdgeInsets.all(12),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            if (_loading || state.busy)
              Text(
                'Carregando…',
                textAlign: TextAlign.center,
                style: LimiarText.body,
              )
            else if (error != null ||
                code == null ||
                link == null ||
                !state.ready) ...[
              Semantics(
                liveRegion: true,
                child: Text(
                  error is SocialException
                      ? socialErrorText(error.failure)
                      : kFriendsUnavailable,
                  style: LimiarText.body,
                  textAlign: TextAlign.center,
                ),
              ),
              const SizedBox(height: 8),
              StoneButton(label: 'Tentar de novo', onTap: _load),
            ] else ...[
              Center(child: FriendQr(data: '$link', size: 190)),
              const SizedBox(height: 8),
              Text(
                code,
                style: LimiarText.button.copyWith(color: Clareira.title),
                textAlign: TextAlign.center,
              ),
              const SizedBox(height: 8),
              ProfileAction(
                label: 'Compartilhar',
                onTap: () async {
                  if (!await openShareSheet(inviteMessage(code, link)) &&
                      mounted) {
                    await _copy('$link', kShareFailed);
                  }
                },
              ),
              const SizedBox(height: 8),
              Row(
                children: [
                  Expanded(
                    child: StoneButton(
                      label: 'Copiar código',
                      onTap: () => _copy(code, 'Código copiado.'),
                    ),
                  ),
                  const SizedBox(width: 8),
                  Expanded(
                    child: StoneButton(
                      label: 'Copiar link',
                      onTap: () => _copy('$link', 'Link copiado.'),
                    ),
                  ),
                ],
              ),
              if (_message != null)
                Semantics(
                  liveRegion: true,
                  child: Text(_message!, style: LimiarText.body),
                ),
            ],
          ],
        ),
      ),
    );
  }
}
