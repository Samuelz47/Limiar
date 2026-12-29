/// Acesso à Política de Privacidade e aos Termos dentro do app (`docs/05` §4.2, P-925): o Google Play
/// exige o link da Política também no app.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/browser/external_browser.dart';
import '../lobby/lobby_screen.dart' show LobbyButton;

const String kPrivacyPolicyUrl = 'https://limiar.mastsoft.tech/privacidade/';

/// Os Termos inteiros; o `kTermsUrl` da compra de fichas vai direto à seção do vendedor.
const String kTermsPageUrl = 'https://limiar.mastsoft.tech/termos';

const String kPrivacyPolicyButton = 'POLÍTICA DE PRIVACIDADE';
const String kTermsPageButton = 'TERMOS DE USO';
const String kLegalOpenFailed =
    'Não foi possível abrir o navegador. O endereço é:';

class LegalLinks extends StatefulWidget {
  const LegalLinks({super.key, this.openUrl = openExternalBrowser});

  final UrlOpener openUrl;

  @override
  State<LegalLinks> createState() => _LegalLinksState();
}

class _LegalLinksState extends State<LegalLinks> {
  /// Endereço que o aparelho não abriu.
  String? _failed;

  Future<void> _open(String url) async {
    var opened = false;
    try {
      opened = await widget.openUrl(Uri.parse(url));
    } on Object {
      opened = false;
    }
    if (mounted) setState(() => _failed = opened ? null : url);
  }

  @override
  Widget build(BuildContext context) {
    final failed = _failed;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        LobbyButton(
          label: kPrivacyPolicyButton,
          onTap: () => unawaited(_open(kPrivacyPolicyUrl)),
        ),
        const SizedBox(height: 8),
        LobbyButton(
          label: kTermsPageButton,
          onTap: () => unawaited(_open(kTermsPageUrl)),
        ),
        if (failed != null) ...<Widget>[
          const SizedBox(height: 8),
          Semantics(
            liveRegion: true,
            child: Text(
              '$kLegalOpenFailed $failed',
              textAlign: TextAlign.center,
              style: LimiarText.body,
            ),
          ),
        ],
      ],
    );
  }
}
