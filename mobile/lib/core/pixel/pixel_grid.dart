import 'dart:math' as math;

import 'package:flutter/widgets.dart';

/// Medidas da grade de pixel de arte (`docs/05` §2.4).
///
/// - **ap** (pixel de arte): unidade de layout de todo sprite e elemento pixelado.
/// - `artScale`: pixels **físicos** por ap = `clamp(floor(larguraFísica / 180), 3, 8)`.
/// - 1 ap em dp = `artScale / devicePixelRatio`.
@immutable
final class PixelGridData {
  const PixelGridData({required this.artScale, required this.devicePixelRatio})
      : assert(artScale > 0),
        assert(devicePixelRatio > 0);

  /// Escala pela largura física da tela (180 ap de largura, no mínimo 3 px por ap e no máximo 8).
  factory PixelGridData.fromPhysicalWidth(
    double physicalWidth,
    double devicePixelRatio,
  ) {
    return PixelGridData(
      artScale: artScaleFor(physicalWidth),
      devicePixelRatio: devicePixelRatio,
    );
  }

  factory PixelGridData.fromMediaQuery(MediaQueryData media) {
    return PixelGridData.fromPhysicalWidth(
      media.size.width * media.devicePixelRatio,
      media.devicePixelRatio,
    );
  }

  static const int minArtScale = 3;
  static const int maxArtScale = 8;

  /// Largura da tela em ap que a fórmula mira.
  static const int targetWidthAp = 180;

  /// `clamp(floor(larguraFísica / 180), 3, 8)`.
  static int artScaleFor(double physicalWidth) {
    final scale = (physicalWidth / targetWidthAp).floor();
    return math.min(math.max(scale, minArtScale), maxArtScale);
  }

  /// Pixels físicos por ap. Inteiro: é o que mantém o sprite nítido.
  final int artScale;

  final double devicePixelRatio;

  /// 1 ap em dp (`artScale / devicePixelRatio`).
  double get ap => artScale / devicePixelRatio;

  /// [value] ap em dp.
  double toDp(num value) => value * ap;

  /// [dp] em ap (fracionário).
  double toAp(double dp) => dp / ap;

  /// Arredonda [dp] para o múltiplo de 1 ap mais próximo (posição de repouso, `PixelSnap`).
  double snap(double dp) => (dp / ap).round() * ap;

  Offset snapOffset(Offset offset) => Offset(snap(offset.dx), snap(offset.dy));

  Size snapSize(Size size) => Size(snap(size.width), snap(size.height));

  /// Tamanho de um sprite de [spritePx] pixels com [pxPerAp] pixels de sprite por ap
  /// (1 para pixel art "1×", 4 para faces e versos HD, 2 para avatares; `docs/05` §2.4).
  double spriteExtentDp(int spritePx, {int pxPerAp = 1}) =>
      spritePx / pxPerAp * ap;

  @override
  bool operator ==(Object other) =>
      other is PixelGridData &&
      other.artScale == artScale &&
      other.devicePixelRatio == devicePixelRatio;

  @override
  int get hashCode => Object.hash(artScale, devicePixelRatio);

  @override
  String toString() =>
      'PixelGridData(artScale: $artScale, dpr: $devicePixelRatio, ap: ${ap}dp)';
}

/// Fornece a [PixelGridData] da tela à subárvore. `PixelGrid.of(context)` a lê.
///
/// Coloque uma vez perto da raiz (dentro do `MediaQuery`). Sem ele, [of] calcula a partir do
/// `MediaQuery` na hora, com o mesmo resultado: o widget existe para fixar a grade (testes,
/// pré-visualizações) e para só reconstruir quem depende dela quando a escala muda.
class PixelGrid extends StatelessWidget {
  const PixelGrid({super.key, this.data, required this.child});

  /// Força a grade (testes, goldens). `null`: deriva do `MediaQuery`.
  final PixelGridData? data;
  final Widget child;

  static PixelGridData of(BuildContext context) {
    final scope = context.dependOnInheritedWidgetOfExactType<_PixelGridScope>();
    if (scope != null) return scope.data;
    return PixelGridData.fromMediaQuery(MediaQuery.of(context));
  }

  @override
  Widget build(BuildContext context) {
    return _PixelGridScope(
      data: data ?? PixelGridData.fromMediaQuery(MediaQuery.of(context)),
      child: child,
    );
  }
}

class _PixelGridScope extends InheritedWidget {
  const _PixelGridScope({required this.data, required super.child});

  final PixelGridData data;

  @override
  bool updateShouldNotify(_PixelGridScope oldWidget) => data != oldWidget.data;
}
