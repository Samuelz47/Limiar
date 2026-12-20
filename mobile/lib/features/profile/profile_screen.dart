/// Tela de Perfil (`docs/05` §4.2, M4-T10): avatar, nome gerado, itens equipados e o aviso de
/// conta convidada. Só leitura do que o servidor devolveu e do que ele aceitou equipar.
library;

import 'package:flutter/widgets.dart';

import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../lobby/lobby_screen.dart' show LobbyButton;
import '../shop/shop_api.dart';
import '../shop/shop_screen.dart' show ThemeSwatch;
import '../table/widgets/card_sprite.dart';
import 'equipped_store.dart';
import 'wallet_store.dart';

const String kGuestNotice =
    'Conta convidada: vincular em breve. Seu progresso fica neste aparelho.';

class ProfileScreen extends StatelessWidget {
  const ProfileScreen({
    super.key,
    required this.displayName,
    required this.equipped,
    required this.wallet,
    this.nameOf,
    this.onBack,
    this.onShop,
  });

  /// Nome gerado da conta (`/api/me`); vazio mostra "Jogador".
  final String displayName;
  final EquippedStore equipped;
  final WalletStore wallet;

  /// Nome do item no catálogo (se a loja já carregou); sem ele, o próprio sku.
  final String Function(String sku)? nameOf;
  final VoidCallback? onBack;
  final VoidCallback? onShop;

  @override
  Widget build(BuildContext context) {
    return ColoredBox(
      color: LimiarColors.felt900,
      child: SafeArea(
        child: ListenableBuilder(
          listenable: Listenable.merge(<Listenable>[equipped, wallet]),
          builder: (context, _) => _body(),
        ),
      ),
    );
  }

  Widget _body() {
    final avatar = equipped.skuOf(CosmeticType.avatar);
    final balance = wallet.balance;
    return Padding(
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          Row(
            children: <Widget>[
              if (onBack != null) ...<Widget>[
                LobbyButton(label: 'VOLTAR', onTap: onBack),
                const SizedBox(width: 12),
              ],
              Expanded(child: Text('Perfil', style: LimiarText.title)),
            ],
          ),
          const SizedBox(height: 16),
          Center(
            child: Image.asset(
              'assets/sprites/avatars/$avatar.png',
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
          if (balance != null) ...<Widget>[
            const SizedBox(height: 4),
            Center(child: PixelDigits.chips(balance, scale: 3, color: LimiarColors.gold300)),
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
                  child: ThemeSwatch(theme: equipped.theme),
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
                    'assets/sprites/avatars/$avatar.png',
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
          const Spacer(),
          Semantics(
            liveRegion: false,
            child: PixelPanel(
              style: PixelPanelStyle.surface,
              paddingAp: Spacing.s3,
              child: Text(
                kGuestNotice,
                key: const Key('profile-guest'),
                style: LimiarText.caption,
              ),
            ),
          ),
          if (onShop != null) ...<Widget>[
            const SizedBox(height: 8),
            LobbyButton(
              label: 'IR PARA A LOJA',
              style: PixelPanelStyle.primary,
              onTap: onShop,
            ),
          ],
        ],
      ),
    );
  }

  String _name(String sku) => nameOf?.call(sku) ?? sku;
}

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
          Text(
            name,
            textAlign: TextAlign.center,
            style: LimiarText.caption,
          ),
        ],
      ),
    );
  }
}
