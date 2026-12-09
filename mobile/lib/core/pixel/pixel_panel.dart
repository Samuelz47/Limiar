import 'dart:math' as math;

import 'package:flutter/rendering.dart';
import 'package:flutter/widgets.dart';

import '../../app/theme/tokens.dart';
import 'pixel_grid.dart';

/// Cores de um [PixelPanel]. Só tokens da paleta (`docs/05` §2.1): nada de cor derivada, para os
/// painéis caberem nas 32 cores dos sprites.
@immutable
final class PixelPanelStyle {
  const PixelPanelStyle({
    required this.fill,
    required this.highlight,
    required this.shadow,
    this.border = LimiarColors.ink900,
    this.onFill = LimiarColors.text100,
  });

  /// Miolo.
  final Color fill;

  /// Chanfro claro: em cima e à esquerda (invertido com `pressed`).
  final Color highlight;

  /// Chanfro escuro: embaixo e à direita.
  final Color shadow;

  /// Contorno de 1 ap.
  final Color border;

  /// Cor de texto/ícone que passa AA sobre [fill] (`test/theme/tokens_test.dart` confere).
  final Color onFill;

  /// Placa e superfície sobre o feltro (HUD, limite, pote).
  static const PixelPanelStyle surface = PixelPanelStyle(
    fill: LimiarColors.felt800,
    highlight: LimiarColors.felt700,
    shadow: LimiarColors.felt900,
  );

  /// Barra de ações e sheets.
  static const PixelPanelStyle sheet = PixelPanelStyle(
    fill: LimiarColors.graphite800,
    highlight: LimiarColors.graphite600,
    shadow: LimiarColors.abyss,
  );

  /// Botão secundário e slot.
  static const PixelPanelStyle button = PixelPanelStyle(
    fill: LimiarColors.graphite600,
    highlight: LimiarColors.graphite400,
    shadow: LimiarColors.graphite800,
  );

  /// Botão primário (pote, limite, vitória): dourado fosco; `gold700` é a sombra e a borda
  /// escura do chanfro.
  static const PixelPanelStyle primary = PixelPanelStyle(
    fill: LimiarColors.gold500,
    highlight: LimiarColors.gold300,
    shadow: LimiarColors.gold700,
    onFill: LimiarColors.ink900, // text100 sobre dourado não passa de 2:1
  );

  /// Perigo: estouro, all-in. Nunca só cor (`docs/05` §2.1): acompanhe de ícone e texto.
  static const PixelPanelStyle danger = PixelPanelStyle(
    fill: LimiarColors.crimson500,
    highlight: LimiarColors.crimson300,
    shadow: LimiarColors.crimson800,
  );

  /// Toast positivo ("salvo!").
  static const PixelPanelStyle positive = PixelPanelStyle(
    fill: LimiarColors.jade700,
    highlight: LimiarColors.jade400,
    shadow: LimiarColors.felt900,
  );

  /// Botão desabilitado.
  static const PixelPanelStyle disabled = PixelPanelStyle(
    fill: LimiarColors.graphite800,
    highlight: LimiarColors.graphite600,
    shadow: LimiarColors.abyss,
    onFill:
        LimiarColors.text500, // desabilitado fica fora da regra de contraste
  );

  PixelPanelStyle copyWith({
    Color? fill,
    Color? highlight,
    Color? shadow,
    Color? border,
    Color? onFill,
  }) {
    return PixelPanelStyle(
      fill: fill ?? this.fill,
      highlight: highlight ?? this.highlight,
      shadow: shadow ?? this.shadow,
      border: border ?? this.border,
      onFill: onFill ?? this.onFill,
    );
  }

  @override
  bool operator ==(Object other) =>
      other is PixelPanelStyle &&
      other.fill == fill &&
      other.highlight == highlight &&
      other.shadow == shadow &&
      other.border == border &&
      other.onFill == onFill;

  @override
  int get hashCode => Object.hash(fill, highlight, shadow, border, onFill);
}

/// Painel pixelado desenhado em código, sem sprite (`docs/05` §3.1): contorno de 1 ap, chanfro
/// de 1 ap claro em cima e à esquerda e escuro embaixo e à direita, cantos cortados em 1 ap.
///
/// Serve de botão, placa, sheet e toast. O tamanho é sempre um número inteiro de ap (arredonda
/// para cima), então a borda cai na grade física. [paddingAp] é a folga entre o chanfro e o
/// [child] (padrão `Spacing.s2` = 4 ap). Use [widthAp]/[heightAp] para tamanho fixo.
///
/// Alvo de toque ≥ 48 dp é do botão que usa o painel, não do desenho (`docs/05` §2.4).
class PixelPanel extends SingleChildRenderObjectWidget {
  const PixelPanel({
    super.key,
    super.child,
    this.style = PixelPanelStyle.surface,
    this.paddingAp = Spacing.s2,
    this.widthAp,
    this.heightAp,
    this.pressed = false,
  });

  final PixelPanelStyle style;

  /// Folga interna em ap (além do contorno e do chanfro, que somam 2 ap por lado).
  final int paddingAp;

  /// Tamanho fixo em ap (`null`: cresce com o filho).
  final int? widthAp;
  final int? heightAp;

  /// Inverte o chanfro (botão apertado).
  final bool pressed;

  /// Espessura do contorno + chanfro por lado, em ap.
  static const int frameAp = 2;

  @override
  RenderPixelPanel createRenderObject(BuildContext context) => RenderPixelPanel(
        grid: PixelGrid.of(context),
        style: style,
        paddingAp: paddingAp,
        widthAp: widthAp,
        heightAp: heightAp,
        pressed: pressed,
      );

  @override
  void updateRenderObject(BuildContext context, RenderPixelPanel renderObject) {
    renderObject
      ..grid = PixelGrid.of(context)
      ..style = style
      ..paddingAp = paddingAp
      ..widthAp = widthAp
      ..heightAp = heightAp
      ..pressed = pressed;
  }
}

class RenderPixelPanel extends RenderShiftedBox {
  RenderPixelPanel({
    required PixelGridData grid,
    required PixelPanelStyle style,
    required int paddingAp,
    required int? widthAp,
    required int? heightAp,
    required bool pressed,
  })  : _grid = grid,
        _style = style,
        _paddingAp = paddingAp,
        _widthAp = widthAp,
        _heightAp = heightAp,
        _pressed = pressed,
        super(null);

  PixelGridData _grid;
  PixelPanelStyle _style;
  int _paddingAp;
  int? _widthAp;
  int? _heightAp;
  bool _pressed;

  set grid(PixelGridData v) {
    if (_grid == v) return;
    _grid = v;
    markNeedsLayout();
  }

  set style(PixelPanelStyle v) {
    if (_style == v) return;
    _style = v;
    markNeedsPaint();
  }

  set paddingAp(int v) {
    if (_paddingAp == v) return;
    _paddingAp = v;
    markNeedsLayout();
  }

  set widthAp(int? v) {
    if (_widthAp == v) return;
    _widthAp = v;
    markNeedsLayout();
  }

  set heightAp(int? v) {
    if (_heightAp == v) return;
    _heightAp = v;
    markNeedsLayout();
  }

  set pressed(bool v) {
    if (_pressed == v) return;
    _pressed = v;
    markNeedsPaint();
  }

  double get _inset => _grid.toDp(PixelPanel.frameAp + _paddingAp);

  /// Arredonda para cima ao múltiplo de 1 ap (folga de ponto flutuante de 1e-6 ap).
  double _ceilAp(double dp) => (dp / _grid.ap - 1e-6).ceil() * _grid.ap;

  Size _sizeFor(BoxConstraints c, Size childSize) {
    final fixedW = _widthAp == null ? null : _grid.toDp(_widthAp!);
    final fixedH = _heightAp == null ? null : _grid.toDp(_heightAp!);
    final w = fixedW ?? _ceilAp(childSize.width + 2 * _inset);
    final h = fixedH ?? _ceilAp(childSize.height + 2 * _inset);
    return c.constrain(Size(w, h));
  }

  BoxConstraints _childConstraints(BoxConstraints c) {
    final inner = c.deflate(EdgeInsets.all(_inset));
    final fixedW = _widthAp == null ? null : _grid.toDp(_widthAp!) - 2 * _inset;
    final fixedH =
        _heightAp == null ? null : _grid.toDp(_heightAp!) - 2 * _inset;
    return BoxConstraints(
      minWidth: fixedW != null ? math.max(0, fixedW) : inner.minWidth,
      maxWidth: fixedW != null ? math.max(0, fixedW) : inner.maxWidth,
      minHeight: fixedH != null ? math.max(0, fixedH) : inner.minHeight,
      maxHeight: fixedH != null ? math.max(0, fixedH) : inner.maxHeight,
    );
  }

  @override
  Size computeDryLayout(BoxConstraints constraints) {
    final child = this.child;
    final childSize = child == null
        ? Size.zero
        : child.getDryLayout(_childConstraints(constraints));
    return _sizeFor(constraints, childSize);
  }

  @override
  void performLayout() {
    final child = this.child;
    var childSize = Size.zero;
    if (child != null) {
      child.layout(_childConstraints(constraints), parentUsesSize: true);
      childSize = child.size;
    }
    size = _sizeFor(constraints, childSize);
    if (child != null) {
      final data = child.parentData! as BoxParentData;
      // centraliza o filho na área interna (só difere com tamanho fixo ou restrição maior)
      data.offset = Offset(
        math.max(_inset, (size.width - childSize.width) / 2),
        math.max(_inset, (size.height - childSize.height) / 2),
      );
    }
  }

  @override
  void paint(PaintingContext context, Offset offset) {
    paintPixelPanel(
      context.canvas,
      offset & size,
      apDp: _grid.ap,
      style: _style,
      pressed: _pressed,
    );
    final child = this.child;
    if (child != null) {
      final data = child.parentData! as BoxParentData;
      context.paintChild(child, offset + data.offset);
    }
  }
}

/// Desenha o painel em [rect], na grade de [apDp]. Só `drawRect`, sem anti-aliasing.
///
/// Em ap (x para a direita, y para baixo), com `w × h` o tamanho em ap:
/// contorno nas bordas sem os 4 cantos; miolo `[1, w-1) × [1, h-1)`; chanfro claro no topo
/// (`x 1…w-2`) e na esquerda (`y 1…h-3`); escuro embaixo (`x 1…w-2`) e na direita (`y 2…h-2`).
/// Abaixo de 4×4 ap só cabe contorno e miolo.
void paintPixelPanel(
  Canvas canvas,
  Rect rect, {
  required double apDp,
  required PixelPanelStyle style,
  bool pressed = false,
}) {
  final w = (rect.width / apDp).round();
  final h = (rect.height / apDp).round();
  if (w < 2 || h < 2) return;

  final paint = Paint()..isAntiAlias = false;
  void box(Color color, int x0, int y0, int x1, int y1) {
    // [x0, x1) × [y0, y1) em ap
    if (x1 <= x0 || y1 <= y0) return;
    canvas.drawRect(
      Rect.fromLTRB(
        rect.left + x0 * apDp,
        rect.top + y0 * apDp,
        rect.left + x1 * apDp,
        rect.top + y1 * apDp,
      ),
      paint..color = color,
    );
  }

  // contorno: 4 lados sem os cantos
  box(style.border, 1, 0, w - 1, 1);
  box(style.border, 1, h - 1, w - 1, h);
  box(style.border, 0, 1, 1, h - 1);
  box(style.border, w - 1, 1, w, h - 1);
  // miolo
  box(style.fill, 1, 1, w - 1, h - 1);
  if (w < 4 || h < 4) return;

  final light = pressed ? style.shadow : style.highlight;
  final dark = pressed ? style.highlight : style.shadow;
  box(light, 1, 1, w - 1, 2); // topo
  box(light, 1, 2, 2, h - 2); // esquerda (sem o canto inferior)
  box(dark, 1, h - 2, w - 1, h - 1); // base
  box(dark, w - 2, 2, w - 1, h - 2); // direita (sem o canto superior)
}
