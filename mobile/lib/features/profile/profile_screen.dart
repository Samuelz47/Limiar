import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/auth/account_controller.dart';
import '../../core/ads/rewarded_service.dart';
import '../../core/browser/external_browser.dart';
import '../../core/pixel/pixel.dart';
import '../../core/scenery.dart';
import '../lobby/clareira.dart';
import '../shop/clareira_kit.dart';
import '../shop/shop_api.dart';
import '../table/widgets/card_sprite.dart';
import '../table/widgets/settings_sheet.dart' show SettingsButton, SettingsKeys;
import 'account_panel.dart';
import 'equipped_store.dart';
import 'legal_links.dart';
import 'profile_action.dart';
import 'profile_share.dart';
import 'wallet_store.dart';

class ProfileScreen extends StatelessWidget {
  const ProfileScreen({
    super.key,
    required this.displayName,
    required this.equipped,
    required this.wallet,
    this.nameOf,
    this.onBack,
    this.onShop,
    this.rewarded,
    this.onLicenses,
    this.onTutorial,
    this.onSettings,
    this.onEditNickname,
    this.account,
    this.openUrl = openExternalBrowser,
  });

  /// Nick ou, sem ele, o nome gerado da conta (`/api/me`); vazio mostra "Jogador".
  final String displayName;
  final EquippedStore equipped;
  final WalletStore wallet;

  /// Nome do item no catálogo (se a loja já carregou); sem ele, o próprio sku.
  final String Function(String sku)? nameOf;
  final VoidCallback? onBack;
  final VoidCallback? onShop;

  /// Serviço de anúncios (UMP): com ele, `Privacidade dos anúncios` aparece onde o Google exige
  /// (`05` §4.6, M4-T30). Sem ele (build sem anúncios), o botão não existe.
  final RewardedService? rewarded;

  /// Abre a tela de Licenças (P-65).
  final VoidCallback? onLicenses;

  /// Abre o "Como jogar" (`docs/05` §4.11).
  final VoidCallback? onTutorial;

  /// Abre a Política e os Termos no navegador (P-925).
  final UrlOpener openUrl;

  /// Abre os ajustes Som / Vibração / Reduzir movimento (P-422).
  final VoidCallback? onSettings;

  /// Abre a tela Meu nick (S1-T15); `null` com o social desligado, e o botão não existe.
  final VoidCallback? onEditNickname;

  /// Vínculo, código e exclusão da conta; sem ele, o painel não aparece.
  final AccountController? account;

  @override
  Widget build(BuildContext context) {
    final u = Clareira.unit(context);
    return Stack(
      fit: StackFit.expand,
      children: [
        const ColoredBox(color: Clareira.night),
        const Scenery(scene: 'forest', animate: false),
        SafeArea(
          child: ContentWidth(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                _header(u),
                Expanded(
                  child: _Sections(
                    inset: 5 * u,
                    fullPage: account != null,
                    overview: ListenableBuilder(
                      listenable: Listenable.merge([equipped, wallet]),
                      builder: (context, _) => _overview(u),
                    ),
                    account: _account(u),
                  ),
                ),
              ],
            ),
          ),
        ),
      ],
    );
  }

  Widget _header(double u) => ColoredBox(
    color: Clareira.night.withAlpha(0xAE),
    child: Padding(
      padding: EdgeInsets.symmetric(vertical: 2 * u, horizontal: 2.5 * u),
      child: Row(
        children: [
          SizedBox.square(
            dimension: 48,
            child: onBack == null
                ? null
                : ClareiraTap(
                    key: const Key('scene-back'),
                    label: 'Voltar',
                    onTap: onBack,
                    child: Column(
                      mainAxisAlignment: MainAxisAlignment.center,
                      children: [
                        Transform.flip(
                          flipX: true,
                          child: const PixelImage(
                            'assets/clareira/seta.png',
                            height: 21,
                          ),
                        ),
                        FittedBox(
                          fit: BoxFit.scaleDown,
                          child: Text(
                            'VOLTAR',
                            style: LimiarText.body.copyWith(
                              fontSize: 12,
                              color: Clareira.title,
                            ),
                          ),
                        ),
                      ],
                    ),
                  ),
          ),
          Expanded(
            child: Semantics(
              header: true,
              child: Text(
                'Perfil',
                textAlign: TextAlign.center,
                style: LimiarText.button.copyWith(
                  fontSize: 6.2 * u,
                  color: Clareira.title,
                ),
              ),
            ),
          ),
          SizedBox.square(
            dimension: 48,
            child: onSettings == null
                ? null
                : SettingsButton(key: SettingsKeys.open, onTap: onSettings),
          ),
        ],
      ),
    ),
  );

  Widget _overview(double u) {
    final avatar = equipped.skuOf(CosmeticType.avatar);
    final balance = wallet.balance;
    final theme = equipped.skuOf(CosmeticType.tableTheme);
    final back = equipped.skuOf(CosmeticType.cardBack);
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        SizedBox(height: 12 * u),
        Center(
          child: PixelImage(
            portraitAsset(avatar),
            key: const Key('profile-avatar'),
            width: 25 * u,
            height: 25 * u,
          ),
        ),
        ClareiraFrame(
          padding: EdgeInsets.symmetric(vertical: 2 * u, horizontal: 3 * u),
          child: Column(
            children: [
              Text(
                displayName.isEmpty ? 'Jogador' : displayName,
                key: const Key('profile-name'),
                textAlign: TextAlign.center,
                style: LimiarText.title.copyWith(
                  fontSize: 7 * u,
                  color: Clareira.cream,
                ),
              ),
              Wrap(
                alignment: WrapAlignment.center,
                crossAxisAlignment: WrapCrossAlignment.center,
                spacing: 4 * u,
                children: [
                  if (onEditNickname != null)
                    ClareiraTap(
                      label: 'Editar nick',
                      onTap: onEditNickname,
                      child: ConstrainedBox(
                        constraints: const BoxConstraints(minHeight: 48),
                        child: Center(
                          widthFactor: 1,
                          heightFactor: 1,
                          child: Container(
                            padding: EdgeInsets.symmetric(
                              horizontal: 3 * u,
                              vertical: 2 * u,
                            ),
                            decoration: BoxDecoration(
                              color: Clareira.night,
                              border: Border.all(color: Clareira.bronze),
                            ),
                            child: Text(
                              'Editar nick',
                              style: LimiarText.body.copyWith(
                                color: Clareira.title,
                              ),
                            ),
                          ),
                        ),
                      ),
                    ),
                  if (balance != null)
                    Semantics(
                      label: 'Saldo $balance fichas',
                      excludeSemantics: true,
                      child: FittedBox(
                        fit: BoxFit.scaleDown,
                        child: Row(
                          mainAxisSize: MainAxisSize.min,
                          children: [
                            const ClareiraIcon('ficha', size: 20),
                            const SizedBox(width: 5),
                            PixelDigits.chips(balance, color: Clareira.gold),
                          ],
                        ),
                      ),
                    ),
                ],
              ),
            ],
          ),
        ),
        if (onEditNickname != null) ...[
          SizedBox(height: 3 * u),
          const ProfileShare(),
        ],
        SizedBox(height: 5 * u),
        Text(
          'Equipados',
          style: LimiarText.button.copyWith(
            color: Clareira.gold,
            shadows: const [
              Shadow(
                color: Clareira.night,
                offset: Offset(0, 2),
                blurRadius: 3,
              ),
            ],
            fontSize: 4.6 * u,
          ),
        ),
        SizedBox(height: 2 * u),
        ClareiraFrame(
          padding: EdgeInsets.symmetric(vertical: 3 * u),
          child: Row(
            children: [
              _slot(
                u,
                'Mesa',
                theme,
                AspectRatio(
                  aspectRatio: .5,
                  child: Scenery(scene: sceneForTheme(theme), animate: false),
                ),
              ),
              _slot(
                u,
                'Verso',
                back,
                FittedBox(
                  child: CardSprite(
                    size: CardSize.normal,
                    backSku: back,
                    key: const Key('profile-back'),
                  ),
                ),
              ),
              _slot(u, 'Avatar', avatar, PixelImage(portraitAsset(avatar))),
            ],
          ),
        ),
      ],
    );
  }

  String _name(String sku) => cosmeticName(sku, nameOf?.call(sku) ?? sku);

  Widget _slot(double u, String label, String sku, Widget art) {
    final name = _name(sku);
    return Expanded(
      child: Semantics(
        label: '$label, $name',
        excludeSemantics: true,
        child: Column(
          children: [
            SizedBox(
              height: 15 * u,
              child: Center(child: art),
            ),
            SizedBox(height: 1.5 * u),
            Text(
              label,
              style: LimiarText.body.copyWith(
                color: Clareira.cream,
                fontSize: 4.2 * u,
              ),
            ),
          ],
        ),
      ),
    );
  }

  Widget _account(double u) => Column(
    crossAxisAlignment: CrossAxisAlignment.stretch,
    children: [
      SizedBox(height: 3 * u),
      ColoredBox(
        color: Clareira.night.withAlpha(0xDC),
        child: Padding(
          padding: const EdgeInsets.all(8),
          child: Semantics(
            header: true,
            child: Text(
              'Conta e privacidade',
              textAlign: TextAlign.center,
              style: LimiarText.title.copyWith(
                fontSize: 5.4 * u,
                color: Clareira.title,
              ),
            ),
          ),
        ),
      ),
      const SizedBox(height: 12),
      LegalLinks(openUrl: openUrl),
      if (account != null) ...[
        const SizedBox(height: 12),
        AccountPanel(account: account!),
      ],
      if (rewarded != null) ...[
        const SizedBox(height: 8),
        AdPrivacyButton(service: rewarded!),
      ],
      if (onLicenses != null) ...[
        const SizedBox(height: 8),
        ProfileAction(label: 'LICENÇAS', onTap: onLicenses!),
      ],
      if (onTutorial != null) ...[
        const SizedBox(height: 8),
        ProfileAction(label: 'COMO JOGAR', onTap: onTutorial!),
      ],
      const SizedBox(height: 12),
      ListenableBuilder(
        listenable: equipped,
        builder: (context, _) => ClareiraFrame(
          padding: const EdgeInsets.all(12),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Text('Itens equipados', style: LimiarText.label),
              for (final (label, type) in const [
                ('Mesa', CosmeticType.tableTheme),
                ('Verso', CosmeticType.cardBack),
                ('Avatar', CosmeticType.avatar),
              ])
                Padding(
                  padding: const EdgeInsets.only(top: 6),
                  child: Row(
                    children: [
                      Text(
                        label,
                        style: LimiarText.body.copyWith(color: Clareira.gold),
                      ),
                      const SizedBox(width: 8),
                      Expanded(
                        child: Text(
                          _name(equipped.skuOf(type)),
                          style: LimiarText.body,
                          textAlign: TextAlign.end,
                        ),
                      ),
                    ],
                  ),
                ),
            ],
          ),
        ),
      ),
      if (onShop != null) ...[
        const SizedBox(height: 8),
        ProfileAction(label: 'IR PARA A LOJA', onTap: onShop!),
      ],
      const SizedBox(height: 20),
    ],
  );
}

/// Mantém o painel montado para preservar avisos da conta e a consulta ao UMP.
class _Sections extends StatefulWidget {
  const _Sections({
    required this.inset,
    required this.fullPage,
    required this.overview,
    required this.account,
  });
  final double inset;
  final bool fullPage;
  final Widget overview;
  final Widget account;
  @override
  State<_Sections> createState() => _SectionsState();
}

class _SectionsState extends State<_Sections> {
  final _section = GlobalKey();

  @override
  Widget build(BuildContext context) => LayoutBuilder(
    builder: (context, box) {
      return SingleChildScrollView(
        padding: EdgeInsets.symmetric(horizontal: widget.inset),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            ConstrainedBox(
              constraints: BoxConstraints(
                minHeight: widget.fullPage ? box.maxHeight : 0,
              ),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  widget.overview,
                  const SizedBox(height: 12),
                  ProfileAction(
                    label: 'Conta e privacidade',
                    forward: true,
                    onTap: () {
                      Scrollable.ensureVisible(_section.currentContext!);
                    },
                  ),
                  const SizedBox(height: 16),
                ],
              ),
            ),
            ConstrainedBox(
              key: _section,
              constraints: BoxConstraints(minHeight: box.maxHeight),
              child: widget.account,
            ),
          ],
        ),
      );
    },
  );
}

/// `Privacidade dos anúncios` (M4-T30, P-208): entrada permanente para rever a escolha do UMP.
/// Só aparece quando `privacyOptionsRequired()` for verdadeiro; o toque abre `showPrivacyOptions()`.
/// Enquanto a pergunta não volta (ou se ela falha), o botão não existe: falha fechada.
class AdPrivacyButton extends StatefulWidget {
  const AdPrivacyButton({super.key, required this.service});

  final RewardedService service;

  @override
  State<AdPrivacyButton> createState() => _AdPrivacyButtonState();
}

class _AdPrivacyButtonState extends State<AdPrivacyButton> {
  bool _required = false;

  @override
  void initState() {
    super.initState();
    _ask();
  }

  Future<void> _ask() async {
    try {
      final required = await widget.service.privacyOptionsRequired();
      if (mounted && required != _required) {
        setState(() => _required = required);
      }
    } catch (_) {
      // sem resposta do UMP: sem botão
    }
  }

  Future<void> _open() async {
    try {
      await widget.service.showPrivacyOptions();
    } catch (_) {
      // o formulário é do SDK; falha dele não derruba a tela
    }
    // a escolha pode ter mudado a exigência
    if (mounted) await _ask();
  }

  @override
  Widget build(BuildContext context) {
    if (!_required) return const SizedBox.shrink();
    return ProfileAction(label: kAdPrivacyLabel, onTap: _open);
  }
}

const String kAdPrivacyLabel = 'Privacidade dos anúncios';
