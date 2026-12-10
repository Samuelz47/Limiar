import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';

/// Tamanho de carta (`docs/05` §3.3): normal 28×40 ap (sprite 112×160 px) e mini 14×20 ap
/// (sprite 56×80 px). Sprites HD: 4 px de sprite por ap (D-019).
enum CardSize {
  normal(widthAp: 28, heightAp: 40),
  mini(widthAp: 14, heightAp: 20);

  const CardSize({required this.widthAp, required this.heightAp});

  final int widthAp;
  final int heightAp;

  /// Pixels de sprite por ap nas cartas (D-019).
  static const int spritePxPerAp = 4;

  int get spriteWidthPx => widthAp * spritePxPerAp;
  int get spriteHeightPx => heightAp * spritePxPerAp;

  /// Tamanho em dp na [grid].
  Size sizeDp(PixelGridData grid) =>
      Size(grid.toDp(widthAp), grid.toDp(heightAp));
}

/// Caminhos dos sprites de carta (`docs/05` §3.3).
abstract final class CardSprites {
  /// Verso padrão (grátis, `docs/02` §4) e o das fixtures. Ainda sem sprite (chega com a M3-T13):
  /// cai no verso desenhado em código ([CardBackFallback]).
  static const String defaultBack = 'back_plain';

  /// Valores que têm face (`docs/01` §2): −1 e 1…7.
  static const List<int> values = <int>[-1, 1, 2, 3, 4, 5, 6, 7];

  /// Versos com sprite no repositório (D-019, M3-T13: os 6 SKUs de `02` §4). SKU desconhecido
  /// cai no [CardBackFallback].
  static const Set<String> shippedBacks = <String>{
    'back_plain',
    'back_diamonds',
    'back_waves',
    'back_constellation',
    'back_stained_glass',
    'back_matte_gold',
  };

  static bool isValidValue(int value) => values.contains(value);

  /// `assets/sprites/faces/face_<v>[_mini].png`, `v` ∈ `m1`, `1`…`7`.
  static String faceAsset(int value, CardSize size) {
    if (!isValidValue(value)) {
      throw ArgumentError.value(value, 'value', 'carta sem face (só −1 e 1…7)');
    }
    final v = value < 0 ? 'm${-value}' : '$value';
    return 'assets/sprites/faces/face_$v${_suffix(size)}.png';
  }

  /// `assets/sprites/backs/<sku>[_mini].png`.
  static String backAsset(String sku, CardSize size) =>
      'assets/sprites/backs/$sku${_suffix(size)}.png';

  static String _suffix(CardSize size) => size == CardSize.mini ? '_mini' : '';

  /// Texto do valor em `PixelDigits` (−1 com o sinal de menos, "nunca só cor").
  static String valueText(int value) => value < 0 ? '−${-value}' : '$value';

  /// Decodifica de antemão todas as faces e os versos [backs] que têm sprite, nos dois tamanhos,
  /// para a carta não aparecer vazia no primeiro frame.
  static Future<void> precache(
    BuildContext context, {
    Iterable<String> backs = shippedBacks,
  }) {
    final paths = <String>[
      for (final size in CardSize.values) ...[
        for (final v in values) faceAsset(v, size),
        for (final sku in backs.where(shippedBacks.contains))
          backAsset(sku, size),
      ],
    ];
    return Future.wait(
      paths.map((p) => precacheImage(AssetImage(p), context)),
    );
  }
}

/// Face ou verso de uma carta, sem movimento: o sprite no tamanho do layout, com
/// `FilterQuality.none` (`docs/05` §2.4). Na mini aberta, o valor vem em `PixelDigits` escala 1
/// no canto (`docs/05` §3.1).
///
/// Só desenha o que recebe: [value] `null` = verso do [backSku].
class CardSprite extends StatelessWidget {
  const CardSprite({
    super.key,
    required this.size,
    this.value,
    this.backSku = CardSprites.defaultBack,
    this.brightness = 1,
  }) : assert(brightness >= 0 && brightness <= 1);

  final CardSize size;

  /// −1 ou 1…7 para a face; `null` para o verso.
  final int? value;
  final String backSku;

  /// Multiplica o RGB (1 = normal; 0,7 = carta escurecida na seleção, `docs/05` §5.1).
  final double brightness;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final dp = size.sizeDp(grid);
    final value = this.value;
    if (value == null) {
      if (!CardSprites.shippedBacks.contains(backSku)) {
        return CardBackFallback(size: size, brightness: brightness);
      }
      return _sprite(
        CardSprites.backAsset(backSku, size),
        dp,
        () => CardBackFallback(size: size, brightness: brightness),
      );
    }
    final face = _sprite(
      CardSprites.faceAsset(value, size),
      dp,
      () => CardFaceFallback(size: size, value: value, brightness: brightness),
    );
    if (size == CardSize.normal) return face;
    return Stack(
      children: [
        face,
        Positioned(
          left: grid.toDp(1),
          top: grid.toDp(1),
          child: MiniCornerValue(value: value, brightness: brightness),
        ),
      ],
    );
  }

  Widget _sprite(String asset, Size dp, Widget Function() fallback) {
    return Image.asset(
      asset,
      width: dp.width,
      height: dp.height,
      fit: BoxFit.fill,
      filterQuality: FilterQuality.none,
      isAntiAlias: false,
      gaplessPlayback: true,
      excludeFromSemantics: true,
      color:
          brightness < 1 ? dimColor(const Color(0xFFFFFFFF), brightness) : null,
      colorBlendMode: BlendMode.modulate,
      errorBuilder: (context, error, stack) => fallback(),
    );
  }
}

/// [color] com o RGB multiplicado por [brightness] (alfa intacto).
Color dimColor(Color color, double brightness) => brightness >= 1
    ? color
    : Color.from(
        alpha: color.a,
        red: color.r * brightness,
        green: color.g * brightness,
        blue: color.b * brightness,
      );

/// Valor da mini aberta: `PixelDigits` escala 1 sobre placa `ink900` com 1 ap de margem,
/// dourado (`gold500`) ou `jade400` no −1, como o canto das faces normais (`docs/05` §2.3).
class MiniCornerValue extends StatelessWidget {
  const MiniCornerValue({super.key, required this.value, this.brightness = 1});

  final int value;
  final double brightness;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return ColoredBox(
      color: dimColor(LimiarColors.ink900, brightness),
      child: Padding(
        padding: EdgeInsets.all(grid.toDp(1)),
        child: PixelDigits(
          CardSprites.valueText(value),
          color: dimColor(
            value < 0 ? LimiarColors.jade400 : LimiarColors.gold500,
            brightness,
          ),
        ),
      ),
    );
  }
}

/// Verso desenhado em código para os SKUs ainda sem sprite (`back_plain`, `back_diamonds`,
/// `back_waves`, que chegam com a M3-T13). Placeholder, não é arte final: contorno `ink900`
/// de 1 ap, fundo `felt800`, moldura `gold700` de 1 ap a 2 ap da borda.
class CardBackFallback extends StatelessWidget {
  const CardBackFallback({super.key, required this.size, this.brightness = 1});

  final CardSize size;
  final double brightness;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return CustomPaint(
      size: size.sizeDp(grid),
      painter: _PlainCardPainter(
        apDp: grid.ap,
        widthAp: size.widthAp,
        heightAp: size.heightAp,
        fill: dimColor(LimiarColors.felt800, brightness),
        frame: dimColor(LimiarColors.gold700, brightness),
        outline: dimColor(LimiarColors.ink900, brightness),
        frameInsetAp: size == CardSize.mini ? 1 : 2,
      ),
    );
  }
}

/// Face desenhada em código se o sprite de uma face faltar (não deveria: as 16 estão no repo).
/// Papel com o valor em `PixelDigits` no canto.
class CardFaceFallback extends StatelessWidget {
  const CardFaceFallback({
    super.key,
    required this.size,
    required this.value,
    this.brightness = 1,
  });

  final CardSize size;
  final int value;
  final double brightness;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return CustomPaint(
      size: size.sizeDp(grid),
      painter: _PlainCardPainter(
        apDp: grid.ap,
        widthAp: size.widthAp,
        heightAp: size.heightAp,
        fill: dimColor(LimiarColors.paper100, brightness),
        frame: dimColor(LimiarColors.paper300, brightness),
        outline: dimColor(LimiarColors.ink900, brightness),
        frameInsetAp: size == CardSize.mini ? 1 : 2,
      ),
      child: Align(
        alignment: Alignment.topLeft,
        child: Padding(
          padding: EdgeInsets.all(grid.toDp(2)),
          child: PixelDigits(
            CardSprites.valueText(value),
            scale: size == CardSize.mini ? 1 : 2,
            color: dimColor(
              value < 0 ? LimiarColors.jade400 : LimiarColors.cardInk,
              brightness,
            ),
          ),
        ),
      ),
    );
  }
}

/// Só retângulos alinhados à grade, sem anti-aliasing (`docs/05` §2.4).
class _PlainCardPainter extends CustomPainter {
  const _PlainCardPainter({
    required this.apDp,
    required this.widthAp,
    required this.heightAp,
    required this.fill,
    required this.frame,
    required this.outline,
    required this.frameInsetAp,
  });

  final double apDp;
  final int widthAp;
  final int heightAp;
  final Color fill;
  final Color frame;
  final Color outline;
  final int frameInsetAp;

  Rect _ap(num l, num t, num r, num b) =>
      Rect.fromLTRB(l * apDp, t * apDp, r * apDp, b * apDp);

  @override
  void paint(Canvas canvas, Size size) {
    Paint p(Color c) => Paint()
      ..color = c
      ..isAntiAlias = false;
    final w = widthAp, h = heightAp, i = frameInsetAp;
    // contorno de 1 ap sem os 4 cantos (canto "arredondado" de pixel art)
    canvas
      ..drawRect(_ap(1, 0, w - 1, h), p(outline))
      ..drawRect(_ap(0, 1, w, h - 1), p(outline))
      ..drawRect(_ap(1, 1, w - 1, h - 1), p(fill));
    // moldura interna de 1 ap
    final frameRect = Path()
      ..addRect(_ap(i, i, w - i, i + 1))
      ..addRect(_ap(i, h - i - 1, w - i, h - i))
      ..addRect(_ap(i, i + 1, i + 1, h - i - 1))
      ..addRect(_ap(w - i - 1, i + 1, w - i, h - i - 1));
    canvas.drawPath(frameRect, p(frame));
  }

  @override
  bool shouldRepaint(_PlainCardPainter old) =>
      old.apDp != apDp ||
      old.widthAp != widthAp ||
      old.heightAp != heightAp ||
      old.fill != fill ||
      old.frame != frame ||
      old.outline != outline ||
      old.frameInsetAp != frameInsetAp;
}
