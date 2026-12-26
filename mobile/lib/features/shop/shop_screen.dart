/// Tela da Loja (`docs/05` §4.2, M4-T10): abas Mesa / Verso / Avatar, grade de 2 colunas com
/// prévia, preço e `COMPRAR` / `EQUIPAR`. Só mostra o que o servidor devolveu (catálogo, posse,
/// saldo); a compra e o equipar são **intenções** (`AGENTS.md` §4, regra 1). A aba Fichas, de
/// compra com dinheiro real, é a de `chips_view.dart` (§4.10) e só abre por toque.
library;

import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../lobby/lobby_screen.dart' show LobbyButton;
import '../table/widgets/card_widget.dart';
import '../table/widgets/settings_sheet.dart' show IconSprite;
import 'chips_controller.dart';
import 'chips_texts.dart';
import 'chips_view.dart';
import 'shop_api.dart';
import 'shop_controller.dart';

const Map<String, String> kShopTabNames = <String, String>{
  CosmeticType.tableTheme: 'MESA',
  CosmeticType.cardBack: 'VERSO',
  CosmeticType.avatar: 'AVATAR',
};

/// Nome PT-BR da raridade (`rarity` do servidor).
String rarityLabel(String rarity) => switch (rarity) {
  'free' => 'Grátis',
  'common' => 'Comum',
  'rare' => 'Raro',
  'epic' => 'Épico',
  'legendary' => 'Lendário',
  _ => rarity,
};

Color _rarityColor(String rarity) => switch (rarity) {
  'rare' => LimiarColors.jade400,
  'epic' => LimiarColors.gold300,
  'legendary' => LimiarColors.gold500,
  _ => LimiarColors.text300,
};

class ShopScreen extends StatefulWidget {
  const ShopScreen({
    super.key,
    required this.controller,
    this.onBack,
    this.chips,
  });

  final ShopController controller;
  final VoidCallback? onBack;

  /// Compra de fichas (M4-T40); `null` sem servidor ou sem loja: a aba não aparece.
  final ChipsController? chips;

  @override
  State<ShopScreen> createState() => _ShopScreenState();
}

class _ShopScreenState extends State<ShopScreen> {
  /// A Loja abre sempre na aba de mesa: a de fichas, só por toque (`02` §8.4).
  bool _chipsTab = false;

  @override
  void initState() {
    super.initState();
    unawaited(widget.controller.load());
  }

  @override
  Widget build(BuildContext context) {
    return ColoredBox(
      color: LimiarColors.felt900,
      child: SafeArea(
        child: ListenableBuilder(
          listenable: widget.controller,
          builder: (context, _) =>
              ContentWidth(child: _body(widget.controller)),
        ),
      ),
    );
  }

  Widget _body(ShopController c) {
    final balance = c.balance;
    return Padding(
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          Row(
            children: <Widget>[
              if (widget.onBack != null) ...<Widget>[
                LobbyButton(label: 'VOLTAR', onTap: widget.onBack),
                const SizedBox(width: 12),
              ],
              Expanded(child: Text('Loja', style: LimiarText.title)),
              if (balance != null)
                Semantics(
                  label: 'Saldo ${formatChips(balance)} fichas',
                  child: ExcludeSemantics(
                    child: PixelDigits.chips(
                      balance,
                      key: const Key('shop-balance'),
                      scale: 3,
                      color: LimiarColors.gold300,
                    ),
                  ),
                ),
            ],
          ),
          const SizedBox(height: 12),
          _Tabs(
            controller: c,
            chips: widget.chips != null,
            chipsSelected: _chipsTab,
            onType: (type) {
              setState(() => _chipsTab = false);
              c.selectTab(type);
            },
            onChips: () => setState(() => _chipsTab = true),
          ),
          const SizedBox(height: 12),
          if (_chipsTab)
            Expanded(child: ChipsView(controller: widget.chips!))
          else ...<Widget>[
            Expanded(child: _content(c)),
            if (c.notice != null) _Banner(text: c.notice!, positive: true),
            if (c.error != null) _Banner(text: c.error!, positive: false),
            if (c.phase == ShopPhase.failed)
              LobbyButton(label: 'TENTAR DE NOVO', onTap: c.load),
          ],
        ],
      ),
    );
  }

  Widget _content(ShopController c) {
    if (c.phase != ShopPhase.ready) {
      return Center(
        child: Text(
          c.phase == ShopPhase.failed
              ? (c.error ?? kShopLoadError)
              : 'Carregando...',
          key: const Key('shop-placeholder'),
          textAlign: TextAlign.center,
          style: LimiarText.body,
        ),
      );
    }
    final items = c.visibleItems;
    return LayoutBuilder(
      builder: (context, box) {
        // duas colunas, 8 dp entre elas
        final cell = (box.maxWidth - 8) / 2;
        return SingleChildScrollView(
          child: Wrap(
            spacing: 8,
            runSpacing: 8,
            children: <Widget>[
              for (var i = 0; i < items.length; i++)
                SizedBox(
                  width: cell,
                  child: _ItemCell(item: items[i], index: i, controller: c),
                ),
            ],
          ),
        );
      },
    );
  }
}

class _Tabs extends StatelessWidget {
  const _Tabs({
    required this.controller,
    required this.chips,
    required this.chipsSelected,
    required this.onType,
    required this.onChips,
  });

  final ShopController controller;
  final bool chips;
  final bool chipsSelected;
  final ValueChanged<String> onType;
  final VoidCallback onChips;

  @override
  Widget build(BuildContext context) {
    return Row(
      children: <Widget>[
        for (final type in CosmeticType.all) ...<Widget>[
          if (type != CosmeticType.all.first) const SizedBox(width: 8),
          Expanded(
            child: LobbyButton(
              label: kShopTabNames[type]!,
              style: !chipsSelected && controller.tab == type
                  ? PixelPanelStyle.primary
                  : PixelPanelStyle.button,
              onTap: () => onType(type),
            ),
          ),
        ],
        if (chips) ...<Widget>[
          const SizedBox(width: 8),
          Expanded(
            child: LobbyButton(
              key: const Key('shop-tab-chips'),
              label: kChipsTabName,
              style: chipsSelected
                  ? PixelPanelStyle.primary
                  : PixelPanelStyle.button,
              onTap: onChips,
            ),
          ),
        ],
      ],
    );
  }
}

class _ItemCell extends StatelessWidget {
  const _ItemCell({
    required this.item,
    required this.index,
    required this.controller,
  });

  final CatalogItem item;
  final int index;
  final ShopController controller;

  @override
  Widget build(BuildContext context) {
    final busy = controller.busySku != null;
    final equipped = controller.isEquipped(item);
    return Semantics(
      container: true,
      label:
          '${item.name}, ${rarityLabel(item.rarity)}, '
          '${item.owned ? (equipped ? 'equipado' : 'seu') : 'preço ${formatChips(item.price)} fichas'}',
      child: PixelPanel(
        key: Key('shop-item-${item.sku}'),
        style: equipped ? PixelPanelStyle.positive : PixelPanelStyle.surface,
        paddingAp: Spacing.s3,
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: <Widget>[
            SizedBox(
              height: _previewHeight(context, item.type),
              child: Center(
                child: ItemPreview(item: item, index: index),
              ),
            ),
            const SizedBox(height: 4),
            Text(
              item.name,
              textAlign: TextAlign.center,
              style: LimiarText.body.copyWith(
                color: equipped
                    ? PixelPanelStyle.positive.onFill
                    : LimiarColors.text100,
              ),
            ),
            Text(
              rarityLabel(item.rarity),
              textAlign: TextAlign.center,
              style: LimiarText.label.copyWith(
                color: equipped
                    ? PixelPanelStyle.positive.onFill
                    : _rarityColor(item.rarity),
              ),
            ),
            const SizedBox(height: 4),
            if (!item.owned) _Price(price: item.price),
            const SizedBox(height: 4),
            _action(busy, equipped),
          ],
        ),
      ),
    );
  }

  Widget _action(bool busy, bool equipped) {
    if (equipped) {
      return const LobbyButton(label: 'EQUIPADO', onTap: null);
    }
    if (item.owned) {
      return LobbyButton(
        label: 'EQUIPAR',
        onTap: busy ? null : () => unawaited(controller.equip(item.sku)),
      );
    }
    return LobbyButton(
      label: 'COMPRAR',
      style: PixelPanelStyle.primary,
      onTap: busy ? null : () => unawaited(controller.buy(item.sku)),
    );
  }
}

/// Preço do servidor: moeda + fichas em `PixelDigits`.
class _Price extends StatelessWidget {
  const _Price({required this.price});
  final int price;

  @override
  Widget build(BuildContext context) {
    // no iPad a coluna mede menos ap que o preço de 4 dígitos pede: encolhe em vez de estourar
    return FittedBox(
      fit: BoxFit.scaleDown,
      child: Row(
        children: <Widget>[
          const IconSprite('coin', sizeAp: 8),
          const SizedBox(width: 4),
          PixelDigits.chips(
            price,
            key: const Key('shop-price'),
            scale: 2,
            color: LimiarColors.gold300,
          ),
        ],
      ),
    );
  }
}

/// Altura da prévia. A carta é em ap e no iPad (4 dp por ap) passa dos 96 dp das outras prévias: sem
/// esta folga ela sairia achatada.
double _previewHeight(BuildContext context, String type) {
  if (type != CosmeticType.cardBack) return 96;
  final card = PixelGrid.of(context).toDp(CardSize.normal.heightAp);
  return math.max(96, card + 16);
}

/// Prévia do item: tema = faixas das 3 cores com a borda tingida; verso = carta com idle;
/// avatar = sprite. Só desenho (nada de regra).
class ItemPreview extends StatelessWidget {
  const ItemPreview({super.key, required this.item, this.index = 0});

  final CatalogItem item;
  final int index;

  @override
  Widget build(BuildContext context) {
    switch (item.type) {
      case CosmeticType.tableTheme:
        return ThemeSwatch(theme: TableThemeData.bySku(item.sku));
      case CosmeticType.cardBack:
        return CardWidget(
          key: Key('preview-${item.sku}'),
          backSku: item.sku,
          idle: true,
          idleSeed: index,
        );
      default:
        return Image.asset(
          'assets/sprites/avatars/${item.sku}.png',
          key: Key('preview-${item.sku}'),
          width: 96,
          height: 96,
          fit: BoxFit.fill,
          filterQuality: FilterQuality.none,
          isAntiAlias: false,
          gaplessPlayback: true,
          excludeFromSemantics: true,
          errorBuilder: (context, error, stack) =>
              const SizedBox(width: 96, height: 96),
        );
    }
  }
}

/// Mini mesa do tema: três faixas (`deep`, `mid`, `hi`) dentro da borda tingida.
class ThemeSwatch extends StatelessWidget {
  const ThemeSwatch({super.key, required this.theme});

  final TableThemeData theme;

  @override
  Widget build(BuildContext context) {
    return Container(
      width: 96,
      height: 88,
      decoration: BoxDecoration(color: theme.borderTint),
      padding: const EdgeInsets.all(6),
      child: Column(
        children: <Widget>[
          for (final c in <Color>[theme.deep, theme.mid, theme.hi])
            Expanded(
              child: SizedBox.expand(child: ColoredBox(color: c)),
            ),
        ],
      ),
    );
  }
}

class _Banner extends StatelessWidget {
  const _Banner({required this.text, required this.positive});
  final String text;
  final bool positive;

  @override
  Widget build(BuildContext context) {
    final style = positive ? PixelPanelStyle.positive : PixelPanelStyle.danger;
    return Padding(
      padding: const EdgeInsets.only(top: 8),
      child: Semantics(
        liveRegion: true,
        child: PixelPanel(
          style: style,
          paddingAp: Spacing.s3,
          child: Text(
            text,
            key: Key(positive ? 'shop-notice' : 'shop-error'),
            style: LimiarText.body.copyWith(color: style.onFill),
          ),
        ),
      ),
    );
  }
}
