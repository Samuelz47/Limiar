/// Avatar do assento: o retrato de 64×64 px do guardião (`docs/05` §2.4).
library;

import 'package:flutter/widgets.dart';

import '../../../core/pixel/pixel.dart';
import '../../../core/scenery.dart';

/// Lado do avatar em ap.
const int kAvatarAp = 32;

/// Só desenha: [sku] vem do assento (servidor).
class AvatarSprite extends StatelessWidget {
  const AvatarSprite({
    super.key,
    required this.sku,
    this.brightness = 1,
    this.sizeAp = kAvatarAp,
  });

  final String? sku;

  /// Lado em ap.
  final int sizeAp;

  /// Multiplica o RGB (assento fora da mão fica mais escuro).
  final double brightness;

  @override
  Widget build(BuildContext context) {
    final side = PixelGrid.of(context).toDp(sizeAp);
    return Image.asset(
      portraitAsset(sku),
      width: side,
      height: side,
      fit: BoxFit.fill,
      // menor que o sprite: `none` comeria linhas do rosto
      filterQuality: sizeAp < kAvatarAp
          ? FilterQuality.medium
          : FilterQuality.none,
      isAntiAlias: false,
      gaplessPlayback: true,
      excludeFromSemantics: true,
      color: brightness < 1
          ? Color.from(
              alpha: 1,
              red: brightness,
              green: brightness,
              blue: brightness,
            )
          : null,
      colorBlendMode: BlendMode.modulate,
    );
  }
}
