/// Tela da Loja: o mercador, o item escolhido flutuando sobre a mesa dele, a prateleira e as abas.
/// Só mostra o que o servidor devolveu (catálogo, posse, saldo); a compra e o equipar são
/// **intenções** (`AGENTS.md` §4, regra 1). A aba Fichas, de compra com dinheiro real, é a de
/// `chips_view.dart` (`docs/05` §4.10) e só abre por toque.
library;

import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../../core/scenery.dart';
import '../table/widgets/card_widget.dart';
import 'chips_controller.dart';
import 'chips_texts.dart';
import 'chips_view.dart';
import 'clareira_kit.dart';
import 'coin_pile.dart';
import 'shop_api.dart';
import 'shop_controller.dart';

const Map<String, String> kShopTabNames = <String, String>{
  CosmeticType.tableTheme: 'Mesas',
  CosmeticType.cardBack: 'Versos',
  CosmeticType.avatar: 'Avatares',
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

String _nameOf(CatalogItem item) => cosmeticName(item.sku, item.name);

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
  /// A Loja abre sempre numa aba de cosmético: a de fichas, só por toque (`02` §8.4).
  bool _chipsTab = false;

  /// Item escolhido em cada aba; sem escolha, o equipado.
  final Map<String, String> _picked = <String, String>{};

  ShopController get _c => widget.controller;

  @override
  void initState() {
    super.initState();
    unawaited(_c.load());
  }

  List<CatalogItem> get _shelf => <CatalogItem>[
    for (final i in _c.visibleItems)
      // avatar sem retrato no jogo saiu da vitrine
      if (i.type != CosmeticType.avatar || kAvatars.contains(i.sku)) i,
  ];

  CatalogItem? _selected(List<CatalogItem> shelf) {
    final picked = _picked[_c.tab];
    for (final i in shelf) {
      if (i.sku == picked) return i;
    }
    for (final i in shelf) {
      if (_c.isEquipped(i)) return i;
    }
    return shelf.firstOrNull;
  }

  @override
  Widget build(BuildContext context) => ColoredBox(
    color: Clareira.night,
    child: ListenableBuilder(
      listenable: _c,
      builder: (context, _) => LayoutBuilder(builder: _body),
    ),
  );

  Widget _body(BuildContext context, BoxConstraints box) {
    final h = box.maxHeight;
    final pad = MediaQuery.paddingOf(context);
    final barTop = math.max(pad.top, h * 0.01);
    final trying = _c.trying;
    final confirming = _c.confirming;
    final ready = _c.phase == ShopPhase.ready;
    final shelf = _shelf;
    final item = ready ? _selected(shelf) : null;
    final notice = _c.notice;
    final error = ready ? _c.error : null;

    return Stack(
      fit: StackFit.expand,
      children: <Widget>[
        // o que está coberto não é lido pelo leitor de tela nem anima
        ExcludeSemantics(
          excluding: trying != null || confirming != null,
          child: Stack(
            fit: StackFit.expand,
            children: <Widget>[
              Scenery(scene: 'shop', animate: trying == null),
              Positioned(
                top: h * 0.318,
                height: h * 0.154,
                left: 0,
                right: 0,
                child: _chipsTab
                    ? Center(child: CoinPile(3, width: h * 0.154 * 1.2))
                    : item == null
                    ? const SizedBox.shrink()
                    : _FloatingPiece(
                        key: Key('piece-${item.sku}'),
                        moving: trying == null,
                        onTap: item.type == CosmeticType.tableTheme
                            ? () => _c.tryTable(item.sku)
                            : null,
                        child: ItemArt(item: item),
                      ),
              ),
              Positioned(
                top: _chipsTab ? barTop + kMinTouchTargetDp : h * 0.52,
                left: 0,
                right: 0,
                bottom: 0,
                child: ContentWidth(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: <Widget>[
                      Expanded(
                        child: _chipsTab
                            ? Padding(
                                padding: const EdgeInsets.symmetric(
                                  horizontal: 12,
                                ),
                                child: ChipsView(
                                  controller: widget.chips!,
                                  topSpace:
                                      h * 0.53 - barTop - kMinTouchTargetDp,
                                ),
                              )
                            : _info(item),
                      ),
                      if (!_chipsTab && item != null) ...<Widget>[
                        _Shelf(
                          key: ValueKey<String>('shelf-${_c.tab}'),
                          items: shelf,
                          selected: item.sku,
                          controller: _c,
                          onPick: (sku) =>
                              setState(() => _picked[_c.tab] = sku),
                        ),
                        SizedBox(height: h * 0.022),
                      ],
                      _Tabs(
                        controller: _c,
                        height: math.max(h * 0.14, 72 + pad.bottom),
                        bottom: pad.bottom,
                        chips: widget.chips != null,
                        chipsSelected: _chipsTab,
                        onType: (type) {
                          setState(() => _chipsTab = false);
                          _c.selectTab(type);
                        },
                        onChips: () => setState(() => _chipsTab = true),
                      ),
                    ],
                  ),
                ),
              ),
            ],
          ),
        ),
        if (trying != null)
          ExcludeSemantics(
            excluding: confirming != null,
            child: _TryTable(
              item: trying,
              controller: _c,
              top: barTop,
              action: _action(trying),
            ),
          )
        else
          Positioned(
            top: barTop,
            left: 0,
            right: 0,
            child: ExcludeSemantics(
              excluding: confirming != null,
              child: ContentWidth(
                child: SceneBar(
                  title: 'Loja',
                  onBack: widget.onBack,
                  balance: _balance(),
                ),
              ),
            ),
          ),
        if ((notice ?? error) != null && confirming == null && !_chipsTab)
          Positioned(
            top: barTop + kMinTouchTargetDp + 8,
            left: 16,
            right: 16,
            child: ContentWidth(
              child: SceneNotice(
                text: (error ?? notice)!,
                textKey: Key(error == null ? 'shop-notice' : 'shop-error'),
                style: error == null
                    ? PixelPanelStyle.positive
                    : PixelPanelStyle.danger,
              ),
            ),
          ),
        if (confirming != null) _Confirm(item: confirming, controller: _c),
      ],
    );
  }

  Widget? _balance() {
    final balance = _c.balance;
    if (balance == null) return null;
    return Semantics(
      label: 'Saldo ${formatChips(balance)} fichas',
      child: ExcludeSemantics(
        child: PixelDigits.chips(
          balance,
          key: const Key('shop-balance'),
          color: Clareira.cream,
          shadowColor: LimiarColors.ink900,
        ),
      ),
    );
  }

  Widget _info(CatalogItem? item) {
    if (item == null) {
      final failed = _c.phase == ShopPhase.failed;
      return Padding(
        padding: const EdgeInsets.symmetric(horizontal: 24),
        child: Column(
          mainAxisAlignment: MainAxisAlignment.center,
          children: <Widget>[
            Text(
              failed ? (_c.error ?? kShopLoadError) : 'Carregando...',
              key: const Key('shop-placeholder'),
              textAlign: TextAlign.center,
              style: LimiarText.body.copyWith(color: Clareira.cream),
            ),
            if (failed) ...<Widget>[
              const SizedBox(height: 12),
              StoneButton(
                label: 'Tentar de novo',
                onTap: () => unawaited(_c.load()),
              ),
            ],
          ],
        ),
      );
    }
    final u = Clareira.unit(context);
    return Center(
      child: SingleChildScrollView(
        padding: EdgeInsets.symmetric(horizontal: u * 8, vertical: 4),
        child: Column(
          children: <Widget>[
            Text(
              _nameOf(item),
              key: const Key('shop-selected-name'),
              textAlign: TextAlign.center,
              style: LimiarText.title.copyWith(
                fontSize: u * 6.4,
                color: const Color(0xFFFFE7B6),
              ),
            ),
            const SizedBox(height: 4),
            _PriceLine(item: item),
            SizedBox(height: u * 2.5),
            Row(
              mainAxisAlignment: MainAxisAlignment.center,
              children: <Widget>[
                if (item.type == CosmeticType.tableTheme) ...<Widget>[
                  Expanded(
                    child: StoneButton(
                      key: const Key('shop-try'),
                      label: 'Experimentar',
                      onTap: () => _c.tryTable(item.sku),
                    ),
                  ),
                  SizedBox(width: u * 4),
                  Expanded(child: _action(item)),
                ] else
                  SizedBox(width: u * 42, child: _action(item)),
              ],
            ),
          ],
        ),
      ),
    );
  }

  Widget _action(CatalogItem item) {
    final busy = _c.busySku != null;
    if (_c.isEquipped(item)) {
      return const StoneButton(
        key: Key('shop-action'),
        label: 'Equipado',
        kind: StoneKind.primary,
        onTap: null,
      );
    }
    return StoneButton(
      key: const Key('shop-action'),
      label: item.owned ? 'Equipar' : 'Comprar',
      semanticsLabel: '${item.owned ? 'Equipar' : 'Comprar'} ${_nameOf(item)}',
      kind: StoneKind.primary,
      onTap: busy
          ? null
          : item.owned
          ? () => unawaited(_c.equip(item.sku))
          : () => _c.askBuy(item.sku),
    );
  }
}

/// Preço do servidor, ou o aviso de que o item já é do jogador.
class _PriceLine extends StatelessWidget {
  const _PriceLine({required this.item});
  final CatalogItem item;

  @override
  Widget build(BuildContext context) {
    final style = LimiarText.body.copyWith(
      fontSize: Clareira.unit(context) * 4.5,
      color: const Color(0xFFF8D58F),
    );
    if (item.owned) return Text('Na sua coleção', style: style);
    final price = fullChips(item.price);
    return Semantics(
      label: 'Preço $price fichas',
      excludeSemantics: true,
      child: Row(
        key: const Key('shop-price'),
        mainAxisAlignment: MainAxisAlignment.center,
        children: <Widget>[
          const PixelImage(Clareira.coin, width: 20),
          const SizedBox(width: 6),
          MixedText(price, style: style),
        ],
      ),
    );
  }
}

class _Tabs extends StatelessWidget {
  const _Tabs({
    required this.controller,
    required this.height,
    required this.bottom,
    required this.chips,
    required this.chipsSelected,
    required this.onType,
    required this.onChips,
  });

  final ShopController controller;
  final double height;
  final double bottom;
  final bool chips;
  final bool chipsSelected;
  final ValueChanged<String> onType;
  final VoidCallback onChips;

  @override
  Widget build(BuildContext context) => Container(
    height: height,
    decoration: const BoxDecoration(
      gradient: LinearGradient(
        begin: Alignment.topCenter,
        end: Alignment.bottomCenter,
        colors: <Color>[Color(0xFF10281F), Color(0xFF061714)],
      ),
      border: Border(top: BorderSide(color: Color(0xFF7D6034), width: 2)),
    ),
    child: Row(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        for (final type in CosmeticType.all)
          _tab(
            context,
            key: Key('shop-tab-$type'),
            label: kShopTabNames[type]!,
            selected: !chipsSelected && controller.tab == type,
            onTap: () => onType(type),
            icon: switch (type) {
              CosmeticType.tableTheme => const TableArt(sku: 'theme_graphite'),
              CosmeticType.cardBack => Image.asset(
                CardSprites.backAsset('back_eclipse', CardSize.normal),
                excludeFromSemantics: true,
              ),
              _ => const PixelImage('assets/clareira/avatar_fox.png'),
            },
          ),
        if (chips)
          _tab(
            context,
            key: const Key('shop-tab-chips'),
            label: kChipsTabName,
            selected: chipsSelected,
            onTap: onChips,
            icon: const PixelImage(Clareira.coin),
          ),
      ],
    ),
  );

  Widget _tab(
    BuildContext context, {
    required Key key,
    required String label,
    required bool selected,
    required VoidCallback onTap,
    required Widget icon,
  }) {
    final u = Clareira.unit(context);
    return Expanded(
      child: Semantics(
        button: true,
        selected: selected,
        label: label,
        excludeSemantics: true,
        onTap: onTap,
        child: GestureDetector(
          key: key,
          behavior: HitTestBehavior.opaque,
          onTap: onTap,
          child: Container(
            padding: EdgeInsets.fromLTRB(4, 4, 4, 4 + bottom),
            decoration: BoxDecoration(
              color: selected ? const Color(0x218BAE64) : null,
              border: Border(
                top: BorderSide(
                  color: selected
                      ? const Color(0xFFE8B967)
                      : const Color(0x00000000),
                  width: 3,
                ),
              ),
            ),
            child: Column(
              mainAxisAlignment: MainAxisAlignment.center,
              children: <Widget>[
                Flexible(
                  child: SizedBox.square(
                    dimension: u * 9,
                    child: Center(child: icon),
                  ),
                ),
                const SizedBox(height: 4),
                FittedBox(
                  fit: BoxFit.scaleDown,
                  child: Text(
                    label,
                    maxLines: 1,
                    style: LimiarText.body.copyWith(
                      fontSize: u * 4.25,
                      color: selected
                          ? const Color(0xFFFFDF8C)
                          : const Color(0xFFAABFAC),
                    ),
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// Prateleira: rola de lado só quando os itens não cabem e centra o escolhido.
class _Shelf extends StatefulWidget {
  const _Shelf({
    super.key,
    required this.items,
    required this.selected,
    required this.controller,
    required this.onPick,
  });

  final List<CatalogItem> items;
  final String selected;
  final ShopController controller;
  final ValueChanged<String> onPick;

  @override
  State<_Shelf> createState() => _ShelfState();
}

class _ShelfState extends State<_Shelf> {
  final GlobalKey _current = GlobalKey();

  @override
  void initState() {
    super.initState();
    _center(Duration.zero);
  }

  @override
  void didUpdateWidget(_Shelf old) {
    super.didUpdateWidget(old);
    if (old.selected == widget.selected) return;
    final still = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    _center(still ? Duration.zero : const Duration(milliseconds: 220));
  }

  void _center(Duration duration) {
    WidgetsBinding.instance.addPostFrameCallback((_) {
      final target = _current.currentContext;
      if (!mounted || target == null) return;
      unawaited(
        Scrollable.ensureVisible(target, alignment: 0.5, duration: duration),
      );
    });
  }

  @override
  Widget build(BuildContext context) {
    final u = Clareira.unit(context);
    return LayoutBuilder(
      builder: (context, box) => SingleChildScrollView(
        scrollDirection: Axis.horizontal,
        padding: EdgeInsets.symmetric(horizontal: u * 2, vertical: 4),
        child: ConstrainedBox(
          constraints: BoxConstraints(minWidth: box.maxWidth - u * 4),
          child: Row(
            mainAxisAlignment: MainAxisAlignment.center,
            children: <Widget>[
              for (final (i, item) in widget.items.indexed) ...<Widget>[
                if (i > 0) SizedBox(width: u * 1.45),
                KeyedSubtree(
                  key: item.sku == widget.selected ? _current : null,
                  child: _tile(item, u),
                ),
              ],
            ],
          ),
        ),
      ),
    );
  }

  Widget _tile(CatalogItem item, double u) {
    final selected = item.sku == widget.selected;
    final side = math.max(kMinTouchTargetDp, u * 14.5);
    final String state = item.owned
        ? (widget.controller.isEquipped(item) ? 'equipado' : 'seu')
        : 'preço ${fullChips(item.price)} fichas';
    void pick() => widget.onPick(item.sku);
    return Semantics(
      button: true,
      selected: selected,
      label: '${_nameOf(item)}, ${rarityLabel(item.rarity)}, $state',
      excludeSemantics: true,
      onTap: pick,
      child: GestureDetector(
        key: Key('shop-item-${item.sku}'),
        behavior: HitTestBehavior.opaque,
        onTap: pick,
        child: Transform.translate(
          offset: Offset(0, selected ? -3 : 0),
          child: Container(
            width: side,
            height: side * 1.06,
            padding: const EdgeInsets.all(3),
            decoration: BoxDecoration(
              gradient: LinearGradient(
                begin: Alignment.topCenter,
                end: Alignment.bottomCenter,
                colors: selected
                    ? const <Color>[Color(0xFF28513B), Color(0xFF28513B)]
                    : const <Color>[Color(0xFF0A1615), Color(0xFF21362D)],
              ),
              border: Border.all(
                color: selected
                    ? const Color(0xFFFFDA80)
                    : const Color(0xFF425042),
                width: 2,
              ),
            ),
            child: Center(
              child: ItemArt(key: Key('preview-${item.sku}'), item: item),
            ),
          ),
        ),
      ),
    );
  }
}

/// Desenho do item, na proporção dele, do tamanho que couber.
class ItemArt extends StatelessWidget {
  const ItemArt({super.key, required this.item});

  final CatalogItem item;

  @override
  Widget build(BuildContext context) {
    final sku = item.sku;
    switch (item.type) {
      case CosmeticType.tableTheme:
        return TableArt(sku: sku);
      case CosmeticType.cardBack:
        return AspectRatio(
          aspectRatio: 28 / 40,
          child: Image.asset(
            CardSprites.backAsset(sku, CardSize.normal),
            fit: BoxFit.fill,
            // na prateleira o sprite encolhe: sem filtro o desenho fino some
            filterQuality: FilterQuality.medium,
            gaplessPlayback: true,
            excludeFromSemantics: true,
            errorBuilder: (context, error, stack) => const SizedBox.expand(),
          ),
        );
      default:
        return AspectRatio(
          aspectRatio: 1,
          child: Image.asset(
            portraitAsset(sku),
            fit: BoxFit.contain,
            filterQuality: FilterQuality.none,
            isAntiAlias: false,
            gaplessPlayback: true,
            excludeFromSemantics: true,
            errorBuilder: (context, error, stack) => const SizedBox.expand(),
          ),
        );
    }
  }
}

/// A mesa do tema vista em perspectiva: o recorte da mesa no cenário, achatado numa elipse.
class TableArt extends StatelessWidget {
  const TableArt({super.key, required this.sku});

  final String sku;

  // recorte (4, 45, 192, 270) do cenário de 200×400
  static const double _left = 4 / 200;
  static const double _top = 45 / 400;
  static const double _width = 192 / 200;
  static const double _height = 270 / 400;

  @override
  Widget build(BuildContext context) => AspectRatio(
    aspectRatio: 188 / 110,
    child: ClipOval(
      child: LayoutBuilder(
        builder: (context, box) {
          final w = box.maxWidth / _width;
          final h = box.maxHeight / _height;
          return Stack(
            children: <Widget>[
              Positioned(
                left: -w * _left,
                top: -h * _top,
                width: w,
                height: h,
                child: Scenery(scene: sceneForTheme(sku), animate: false),
              ),
            ],
          );
        },
      ),
    ),
  );
}

/// O item escolhido, flutuando sobre a mesa do mercador.
class _FloatingPiece extends StatefulWidget {
  const _FloatingPiece({
    super.key,
    required this.child,
    required this.moving,
    this.onTap,
  });

  final Widget child;
  final bool moving;

  /// Atalho de toque para experimentar; o leitor de tela usa o botão com o mesmo nome.
  final VoidCallback? onTap;

  @override
  State<_FloatingPiece> createState() => _FloatingPieceState();
}

class _FloatingPieceState extends State<_FloatingPiece>
    with TickerProviderStateMixin {
  late final AnimationController _float = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 4300),
  );
  late final AnimationController _enter = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 260),
  );

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _sync();
  }

  @override
  void didUpdateWidget(_FloatingPiece old) {
    super.didUpdateWidget(old);
    _sync();
  }

  void _sync() {
    final still = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    if (still) {
      _enter.value = 1;
    } else if (_enter.value == 0) {
      unawaited(_enter.forward());
    }
    if (still || !widget.moving) {
      _float
        ..stop()
        ..value = 0;
    } else if (!_float.isAnimating) {
      unawaited(_float.repeat());
    }
  }

  @override
  void dispose() {
    _float.dispose();
    _enter.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => ExcludeSemantics(
    child: Center(
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: widget.onTap,
        child: AnimatedBuilder(
          animation: Listenable.merge(<Listenable>[_float, _enter]),
          builder: (context, child) => Transform.translate(
            offset: Offset(0, -3 * (1 - math.cos(_float.value * 2 * math.pi))),
            child: Transform.scale(
              scale: 0.74 + 0.26 * Curves.easeOutBack.transform(_enter.value),
              child: child,
            ),
          ),
          child: widget.child,
        ),
      ),
    ),
  );
}

/// Experimentar: o cenário da mesa em tela cheia com cartas de exemplo. Nada é enviado ao servidor.
class _TryTable extends StatelessWidget {
  const _TryTable({
    required this.item,
    required this.controller,
    required this.top,
    required this.action,
  });

  final CatalogItem item;
  final ShopController controller;
  final double top;
  final Widget action;

  @override
  Widget build(BuildContext context) {
    final u = Clareira.unit(context);
    var back = CardSprites.defaultBack;
    for (final i in controller.items) {
      if (i.type == CosmeticType.cardBack && controller.isEquipped(i)) {
        back = i.sku;
      }
    }
    return GestureDetector(
      key: const Key('shop-trying'),
      behavior: HitTestBehavior.opaque,
      onTap: () {}, // a Loja, embaixo, não recebe o toque
      child: Stack(
        fit: StackFit.expand,
        children: <Widget>[
          Scenery(scene: sceneForTheme(item.sku)),
          Align(
            alignment: const Alignment(0, -0.1),
            child: ExcludeSemantics(
              child: Row(
                mainAxisSize: MainAxisSize.min,
                children: <Widget>[
                  CardWidget(value: 5, backSku: back),
                  SizedBox(width: u * 2),
                  CardWidget(backSku: back),
                ],
              ),
            ),
          ),
          Positioned(
            top: top,
            left: 0,
            right: 0,
            child: ContentWidth(
              child: SceneBar(
                title: _nameOf(item),
                onBack: controller.closeOverlay,
              ),
            ),
          ),
          Positioned(
            left: 0,
            right: 0,
            bottom: MediaQuery.paddingOf(context).bottom + 20,
            child: ContentWidth(
              child: Column(
                children: <Widget>[
                  _PriceLine(item: item),
                  const SizedBox(height: 10),
                  SizedBox(width: u * 60, child: action),
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }
}

/// Confirmação da compra com fichas, com o preço do servidor.
class _Confirm extends StatelessWidget {
  const _Confirm({required this.item, required this.controller});

  final CatalogItem item;
  final ShopController controller;

  @override
  Widget build(BuildContext context) {
    final body = LimiarText.body.copyWith(fontSize: 19, color: Clareira.cream);
    return Semantics(
      scopesRoute: true,
      namesRoute: true,
      explicitChildNodes: true,
      label: 'Confirmar compra',
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: controller.closeOverlay,
        child: ColoredBox(
          color: const Color(0xCB01130E),
          child: SafeArea(
            child: Center(
              child: SingleChildScrollView(
                padding: const EdgeInsets.all(24),
                child: GestureDetector(
                  behavior: HitTestBehavior.opaque,
                  onTap: () {},
                  child: Container(
                    key: const Key('shop-confirm'),
                    constraints: const BoxConstraints(maxWidth: 360),
                    padding: const EdgeInsets.all(20),
                    decoration: BoxDecoration(
                      gradient: const LinearGradient(
                        begin: Alignment.topCenter,
                        end: Alignment.bottomCenter,
                        colors: <Color>[Color(0xFF245442), Color(0xFF102F26)],
                      ),
                      border: Border.all(color: Clareira.gold, width: 2),
                      boxShadow: const <BoxShadow>[
                        BoxShadow(color: Color(0xFFB69050), spreadRadius: 4),
                      ],
                    ),
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: <Widget>[
                        Text(
                          'Confirmar',
                          textAlign: TextAlign.center,
                          style: LimiarText.title.copyWith(
                            color: Clareira.title,
                          ),
                        ),
                        const SizedBox(height: 16),
                        MixedText(
                          '${_nameOf(item)} · ${fullChips(item.price)} fichas',
                          style: body,
                        ),
                        const SizedBox(height: 20),
                        StoneButton(
                          key: const Key('shop-confirm-buy'),
                          label: 'Confirmar compra',
                          kind: StoneKind.hero,
                          onTap: () => unawaited(controller.confirmBuy()),
                        ),
                        const SizedBox(height: 10),
                        StoneButton(
                          key: const Key('shop-confirm-cancel'),
                          label: 'Cancelar',
                          onTap: controller.closeOverlay,
                        ),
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
