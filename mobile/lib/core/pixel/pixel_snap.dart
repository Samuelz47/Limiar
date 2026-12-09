import 'package:flutter/rendering.dart';
import 'package:flutter/widgets.dart';

import 'pixel_grid.dart';

/// Em repouso, desenha o [child] com o canto superior esquerdo num múltiplo de 1 ap da **tela**
/// (`docs/05` §2.4). Só desloca o desenho (no máximo ½ ap): o layout não muda.
///
/// Em movimento (mola, tilt, voo de ficha) a posição é livre: passe `snapped: false` enquanto a
/// animação roda e `true` quando ela acaba.
class PixelSnap extends SingleChildRenderObjectWidget {
  const PixelSnap({super.key, this.snapped = true, super.child});

  final bool snapped;

  @override
  RenderPixelSnap createRenderObject(BuildContext context) =>
      RenderPixelSnap(grid: PixelGrid.of(context), snapped: snapped);

  @override
  void updateRenderObject(BuildContext context, RenderPixelSnap renderObject) {
    renderObject
      ..grid = PixelGrid.of(context)
      ..snapped = snapped;
  }
}

class RenderPixelSnap extends RenderProxyBox {
  RenderPixelSnap({required PixelGridData grid, required bool snapped})
      : _grid = grid,
        _snapped = snapped;

  PixelGridData _grid;
  bool _snapped;
  Offset _delta = Offset.zero;

  set grid(PixelGridData value) {
    if (_grid == value) return;
    _grid = value;
    markNeedsPaint();
  }

  set snapped(bool value) {
    if (_snapped == value) return;
    _snapped = value;
    markNeedsPaint();
  }

  /// Quanto o último `paint` deslocou o desenho (para teste).
  @visibleForTesting
  Offset get debugSnapDelta => _delta;

  @override
  void paint(PaintingContext context, Offset offset) {
    final child = this.child;
    if (child == null) return;
    if (!_snapped) {
      _delta = Offset.zero;
      context.paintChild(child, offset);
      return;
    }
    // posição do canto na tela (coordenadas lógicas), como o motor de render a vê agora
    final global = localToGlobal(Offset.zero);
    final target = _grid.snapOffset(global);
    _delta = target - global;
    context.paintChild(child, offset + _delta);
  }

  @override
  void applyPaintTransform(RenderObject child, Matrix4 transform) {
    transform.translateByDouble(_delta.dx, _delta.dy, 0, 1);
  }
}
