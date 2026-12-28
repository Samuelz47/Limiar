/// Tela cheia dos estados terminais (`SessionReplaced`, `ClientOutdated`; M3-T17, docs/05 §4.3).
///
/// O hub parou de vez por ordem do servidor: o app não consegue jogar, então um toast que some não
/// serve. A tela é opaca, engole todo toque e mostra o texto PT-BR original e, quando existe, a
/// ação. Só texto e `PixelPanel` (sem asset novo; `AGENTS.md` §4, regra 13). Nada aqui decide o que
/// o servidor já decidiu (regra 1): `SessionReplaced` pode voltar a conectar **por escolha do
/// jogador**; `ClientOutdated` não oferece reconexão, só a página da loja (`ATUALIZAR`, D-275).
library;

import 'dart:async';

import 'package:flutter/foundation.dart' show defaultTargetPlatform;
import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../browser/external_browser.dart';
import '../net/hub_client.dart';
import '../pixel/pixel.dart';
import 'store_link.dart';

/// Textos (docs/05 §4.3).
const String kSessionReplacedTitle = 'Sessão em outro aparelho';
const String kSessionReplacedText =
    'Sua conta foi aberta em outro aparelho. Só um aparelho joga por vez.';
const String kSessionReplacedAction = 'JOGAR AQUI';
const String kClientOutdatedTitle = 'Atualização necessária';
const String kClientOutdatedText =
    'Esta versão do Limiar é antiga demais para jogar. '
    'Atualize o app na loja e abra de novo.';
const String kClientOutdatedAction = 'ATUALIZAR';
const String kStoreOpenFailed =
    'Não foi possível abrir a loja. '
    'Abra a loja do aparelho e atualize o Limiar.';

const Key kTerminalScreenKey = Key('terminal-screen');
const Key kTerminalActionKey = Key('terminal-action');

class TerminalScreen extends StatefulWidget {
  const TerminalScreen({
    super.key,
    required this.reason,
    this.onResume,
    this.appStoreId = kAppStoreId,
    this.openUrl = openExternalBrowser,
  });

  final HubCloseReason reason;

  /// Toque em `JOGAR AQUI` (só para [HubCloseReason.sessionReplaced]).
  final VoidCallback? onResume;

  /// Só para [HubCloseReason.clientOutdated] no iOS (ver [storeUrl]).
  final String appStoreId;

  final UrlOpener openUrl;

  @override
  State<TerminalScreen> createState() => _TerminalScreenState();
}

class _TerminalScreenState extends State<TerminalScreen> {
  bool _openFailed = false;

  Future<void> _openStore(Uri url) async {
    var opened = false;
    try {
      opened = await widget.openUrl(url);
    } on Object {
      opened = false;
    }
    if (mounted) setState(() => _openFailed = !opened);
  }

  @override
  Widget build(BuildContext context) {
    final reason = widget.reason;
    final onResume = widget.onResume;
    final replaced = reason == HubCloseReason.sessionReplaced;
    final title = replaced ? kSessionReplacedTitle : kClientOutdatedTitle;
    final text = replaced ? kSessionReplacedText : kClientOutdatedText;
    final store = replaced
        ? null
        : storeUrl(defaultTargetPlatform, appStoreId: widget.appStoreId);
    final VoidCallback? onAction = replaced
        ? onResume
        : store == null
        ? null
        : () => unawaited(_openStore(store));
    final action = onAction != null;
    // `Listener` opaco: o toque fora do botão para aqui, nada do lobby ou da mesa o recebe.
    return Listener(
      behavior: HitTestBehavior.opaque,
      child: ColoredBox(
        key: kTerminalScreenKey,
        color: LimiarColors.felt900,
        child: SafeArea(
          child: Center(
            child: SingleChildScrollView(
              padding: const EdgeInsets.all(24),
              child: ConstrainedBox(
                constraints: const BoxConstraints(maxWidth: kMaxContentWidthDp),
                child: Semantics(
                  liveRegion: true,
                  container: true,
                  label: '$title. $text',
                  excludeSemantics: !action,
                  child: PixelPanel(
                    style: PixelPanelStyle.sheet,
                    paddingAp: Spacing.s4,
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: <Widget>[
                        Text(
                          title,
                          textAlign: TextAlign.center,
                          style: LimiarText.title,
                        ),
                        const SizedBox(height: 16),
                        Text(
                          text,
                          textAlign: TextAlign.center,
                          style: LimiarText.body,
                        ),
                        if (action) ...<Widget>[
                          const SizedBox(height: 24),
                          _ActionButton(
                            label: replaced
                                ? kSessionReplacedAction
                                : kClientOutdatedAction,
                            onTap: onAction,
                          ),
                        ],
                        if (_openFailed && store != null) ...<Widget>[
                          const SizedBox(height: 16),
                          Semantics(
                            liveRegion: true,
                            child: Text(
                              kStoreOpenFailed,
                              textAlign: TextAlign.center,
                              style: LimiarText.caption,
                            ),
                          ),
                        ],
                      ],
                    ),
                  ),
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}

class _ActionButton extends StatelessWidget {
  const _ActionButton({required this.label, required this.onTap});

  final String label;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    const style = PixelPanelStyle.primary;
    return Semantics(
      button: true,
      label: label,
      excludeSemantics: true,
      child: GestureDetector(
        key: kTerminalActionKey,
        behavior: HitTestBehavior.opaque,
        onTap: onTap,
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
          child: PixelPanel(
            style: style,
            paddingAp: Spacing.s3,
            child: Center(
              widthFactor: 1,
              heightFactor: 1,
              child: Text(
                label,
                textAlign: TextAlign.center,
                style: LimiarText.button.copyWith(color: style.onFill),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
