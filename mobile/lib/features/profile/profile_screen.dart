/// Tela de Perfil (`docs/05` §4.2, M4-T10): avatar, nome gerado, itens equipados e o painel Conta
/// (§4.8, M4-T34). Só leitura do que o servidor devolveu e do que ele aceitou equipar.
library;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/auth/account_controller.dart';
import '../../core/ads/rewarded_service.dart';
import '../../core/browser/external_browser.dart';
import '../../core/pixel/pixel.dart';
import '../../core/scenery.dart';
import '../lobby/lobby_screen.dart' show LobbyButton;
import '../shop/shop_api.dart';

import '../table/widgets/card_sprite.dart';
import '../table/widgets/settings_sheet.dart' show SettingsButton, SettingsKeys;
import 'account_panel.dart';
import 'equipped_store.dart';
import 'legal_links.dart';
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
    return ColoredBox(
      color: LimiarColors.felt900,
      child: SafeArea(
        child: ListenableBuilder(
          listenable: Listenable.merge(<Listenable>[equipped, wallet]),
          builder: (context, _) => ContentWidth(child: _body()),
        ),
      ),
    );
  }

  Widget _body() {
    final avatar = equipped.skuOf(CosmeticType.avatar);
    final balance = wallet.balance;
    const pad = 16.0;
    final top = <Widget>[
      Row(
        children: <Widget>[
          if (onBack != null) ...<Widget>[
            LobbyButton(label: 'VOLTAR', onTap: onBack),
            const SizedBox(width: 12),
          ],
          Expanded(child: Text('Perfil', style: LimiarText.title)),
          if (onSettings != null)
            SettingsButton(key: SettingsKeys.open, onTap: onSettings),
        ],
      ),
      const SizedBox(height: 16),
      Center(
        child: Image.asset(
          portraitAsset(avatar),
          key: const Key('profile-avatar'),
          width: 96,
          height: 96,
          fit: BoxFit.fill,
          filterQuality: FilterQuality.none,
          isAntiAlias: false,
          gaplessPlayback: true,
          excludeFromSemantics: true,
          errorBuilder: (context, error, stack) =>
              const SizedBox(width: 96, height: 96),
        ),
      ),
      const SizedBox(height: 8),
      Text(
        displayName.isEmpty ? 'Jogador' : displayName,
        key: const Key('profile-name'),
        textAlign: TextAlign.center,
        style: LimiarText.title,
      ),
      if (onEditNickname != null) ...<Widget>[
        const SizedBox(height: 4),
        Center(
          child: LobbyButton(label: 'Editar nick', onTap: onEditNickname),
        ),
        const SizedBox(height: 4),
      ],
      if (balance != null) ...<Widget>[
        const SizedBox(height: 4),
        Center(
          child: PixelDigits.chips(
            balance,
            scale: 3,
            color: LimiarColors.gold300,
          ),
        ),
      ],
      const SizedBox(height: 16),
      Text('Equipados', style: LimiarText.label),
      const SizedBox(height: 8),
      Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: <Widget>[
          Expanded(
            child: _Slot(
              label: 'Mesa',
              name: _name(equipped.skuOf(CosmeticType.tableTheme)),
              child: SizedBox.square(
                dimension: 64,
                child: Scenery(
                  scene: sceneForTheme(equipped.theme.sku),
                  animate: false,
                ),
              ),
            ),
          ),
          const SizedBox(width: 8),
          Expanded(
            child: _Slot(
              label: 'Verso',
              name: _name(equipped.skuOf(CosmeticType.cardBack)),
              child: CardSprite(
                key: const Key('profile-back'),
                size: CardSize.mini,
                backSku: equipped.skuOf(CosmeticType.cardBack),
              ),
            ),
          ),
          const SizedBox(width: 8),
          Expanded(
            child: _Slot(
              label: 'Avatar',
              name: _name(avatar),
              child: Image.asset(
                portraitAsset(avatar),
                width: 64,
                height: 64,
                fit: BoxFit.fill,
                filterQuality: FilterQuality.none,
                isAntiAlias: false,
                excludeFromSemantics: true,
                errorBuilder: (context, error, stack) =>
                    const SizedBox(width: 64, height: 64),
              ),
            ),
          ),
        ],
      ),
    ];
    final account = this.account;
    final bottom = <Widget>[
      const SizedBox(height: 16),
      if (account != null) AccountPanel(account: account),
      if (rewarded != null) ...<Widget>[
        const SizedBox(height: 8),
        AdPrivacyButton(service: rewarded!),
      ],
      if (onTutorial != null) ...<Widget>[
        const SizedBox(height: 8),
        LobbyButton(label: 'COMO JOGAR', onTap: onTutorial),
      ],
      const SizedBox(height: 8),
      LegalLinks(openUrl: openUrl),
      if (onShop != null || onLicenses != null) ...<Widget>[
        const SizedBox(height: 8),
        _footer(),
      ],
    ];
    // rola só quando não cabe (360×640 com texto grande); cabendo, o pé fica no fim da tela
    return LayoutBuilder(
      builder: (context, box) => SingleChildScrollView(
        padding: const EdgeInsets.all(pad),
        child: ConstrainedBox(
          constraints: BoxConstraints(minHeight: box.maxHeight - 2 * pad),
          child: Column(
            mainAxisAlignment: MainAxisAlignment.spaceBetween,
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: <Widget>[
              Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: top,
              ),
              Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: bottom,
              ),
            ],
          ),
        ),
      ),
    );
  }

  /// `LICENÇAS` e `IR PARA A LOJA` na mesma linha, para não roubar altura da tela.
  Widget _footer() {
    final licenses = onLicenses == null
        ? null
        : LobbyButton(label: 'LICENÇAS', onTap: onLicenses);
    if (onShop == null) return licenses!;
    return Row(
      children: <Widget>[
        if (licenses != null) ...<Widget>[licenses, const SizedBox(width: 8)],
        Expanded(
          child: LobbyButton(
            label: 'IR PARA A LOJA',
            style: PixelPanelStyle.primary,
            onTap: onShop,
          ),
        ),
      ],
    );
  }

  String _name(String sku) => cosmeticName(sku, nameOf?.call(sku) ?? sku);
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
    return LobbyButton(label: kAdPrivacyLabel, onTap: _open);
  }
}

const String kAdPrivacyLabel = 'Privacidade dos anúncios';

class _Slot extends StatelessWidget {
  const _Slot({required this.label, required this.name, required this.child});

  final String label;
  final String name;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    return PixelPanel(
      style: PixelPanelStyle.surface,
      paddingAp: Spacing.s2,
      child: Column(
        children: <Widget>[
          Text(label, style: LimiarText.label),
          const SizedBox(height: 4),
          SizedBox(height: 80, child: Center(child: child)),
          const SizedBox(height: 4),
          Text(name, textAlign: TextAlign.center, style: LimiarText.caption),
        ],
      ),
    );
  }
}
