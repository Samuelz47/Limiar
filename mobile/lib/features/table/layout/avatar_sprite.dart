/// Avatar do assento: sprite de 64×64 px em 32×32 ap (`docs/05` §2.4 e §3.3, D-019).
library;

import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../core/pixel/pixel.dart';

/// Lado do avatar em ap.
const int kAvatarAp = 32;

/// Avatares que já têm sprite no repositório (`assets/sprites/avatars/`). Os outros SKUs (o
/// servidor ainda manda placeholders como `avatar_bear`) caem no avatar desenhado em código.
const Set<String> kShippedAvatars = <String>{
  'avatar_astronaut',
  'avatar_cat',
  'avatar_dragon',
  'avatar_fox',
  'avatar_owl',
  'avatar_phoenix',
  'avatar_robot',
  'avatar_wolf',
};

/// Só desenha: [sku] e [name] vêm do assento (servidor).
class AvatarSprite extends StatelessWidget {
  const AvatarSprite({
    super.key,
    required this.sku,
    required this.name,
    this.brightness = 1,
  });

  final String? sku;
  final String? name;

  /// Multiplica o RGB (assento fora da mão fica mais escuro).
  final double brightness;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final side = grid.toDp(kAvatarAp);
    final dim = brightness < 1
        ? Color.from(
            alpha: 1,
            red: brightness,
            green: brightness,
            blue: brightness,
          )
        : null;
    Widget fallback() => _AvatarFallback(name: name, side: side, ap: grid.ap);
    final sku = this.sku;
    final child = sku != null && kShippedAvatars.contains(sku)
        ? Image.asset(
            'assets/sprites/avatars/$sku.png',
            width: side,
            height: side,
            fit: BoxFit.fill,
            filterQuality: FilterQuality.none,
            isAntiAlias: false,
            gaplessPlayback: true,
            excludeFromSemantics: true,
            color: dim,
            colorBlendMode: BlendMode.modulate,
            errorBuilder: (context, error, stack) => fallback(),
          )
        : fallback();
    return SizedBox(width: side, height: side, child: child);
  }
}

/// Avatar de código para SKU sem sprite: painel com a inicial do nome (placeholder, não é arte
/// final: os sprites restantes chegam com a M3-T13).
class _AvatarFallback extends StatelessWidget {
  const _AvatarFallback({
    required this.name,
    required this.side,
    required this.ap,
  });

  final String? name;
  final double side;
  final double ap;

  @override
  Widget build(BuildContext context) {
    final n = name?.trim() ?? '';
    final initial = n.isEmpty ? '?' : n.characters.first.toUpperCase();
    return PixelPanel(
      style: PixelPanelStyle.button,
      widthAp: kAvatarAp,
      heightAp: kAvatarAp,
      paddingAp: 0,
      child: Center(
        child: Text(
          initial,
          // O avatar é desenho de pixel: não cresce com a escala de texto.
          textScaler: TextScaler.noScaling,
          style: LimiarText.title.copyWith(color: LimiarColors.text100),
        ),
      ),
    );
  }
}
