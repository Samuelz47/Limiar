import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../app/theme/tokens.dart';
import 'pixel_grid.dart';
import 'pixel_panel.dart';

/// Slider horizontal de pixel art (`docs/05` §4.1: sheet de aposta e de recompra).
///
/// Trabalha com inteiros em `[min, max]`; os limites vêm sempre do servidor. O alvo de toque tem
/// pelo menos [kMinTouchTargetDp] de altura (o desenho é menor). Arrastar ou tocar na trilha move
/// o cursor; sem [onChanged] (ou com `min == max`) fica desabilitado.
class PixelSlider extends StatelessWidget {
  const PixelSlider({
    super.key,
    required this.min,
    required this.max,
    required this.value,
    required this.onChanged,
    this.semanticLabel = 'Valor',
  }) : assert(max >= min);

  final int min;
  final int max;
  final int value;
  final ValueChanged<int>? onChanged;
  final String semanticLabel;

  /// Largura do cursor em ap.
  static const int thumbWidthAp = 8;

  /// Altura do cursor em ap.
  static const int thumbHeightAp = 14;

  /// Altura da trilha em ap.
  static const int trackHeightAp = 4;

  bool get _enabled => onChanged != null && max > min;

  int get _clamped => value.clamp(min, max);

  /// Valor sob a posição [dx] (em dp) numa trilha de largura [width], descontando meio cursor
  /// em cada ponta.
  int valueAt(double dx, double width, PixelGridData grid) {
    final half = grid.toDp(thumbWidthAp) / 2;
    final run = math.max(1.0, width - 2 * half);
    final f = ((dx - half) / run).clamp(0.0, 1.0);
    return min + (f * (max - min)).round();
  }

  void _set(int v) {
    if (v != _clamped) onChanged?.call(v);
  }

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final step = math.max(1, (max - min) ~/ 10);
    return Semantics(
      slider: true,
      enabled: _enabled,
      label: semanticLabel,
      value: '$_clamped',
      increasedValue: '${math.min(max, _clamped + step)}',
      decreasedValue: '${math.max(min, _clamped - step)}',
      onIncrease: _enabled ? () => _set(math.min(max, _clamped + step)) : null,
      onDecrease: _enabled ? () => _set(math.max(min, _clamped - step)) : null,
      child: ConstrainedBox(
        constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
        child: LayoutBuilder(
          builder: (context, box) {
            final width = box.maxWidth;
            return GestureDetector(
              behavior: HitTestBehavior.opaque,
              onTapDown: _enabled
                  ? (d) => _set(valueAt(d.localPosition.dx, width, grid))
                  : null,
              onHorizontalDragStart: _enabled
                  ? (d) => _set(valueAt(d.localPosition.dx, width, grid))
                  : null,
              onHorizontalDragUpdate: _enabled
                  ? (d) => _set(valueAt(d.localPosition.dx, width, grid))
                  : null,
              child: SizedBox(
                height: math.max(kMinTouchTargetDp, grid.toDp(thumbHeightAp)),
                width: width,
                child: CustomPaint(
                  painter: _SliderPainter(
                    apDp: grid.ap,
                    fraction: max == min ? 0 : (_clamped - min) / (max - min),
                    enabled: _enabled,
                  ),
                ),
              ),
            );
          },
        ),
      ),
    );
  }
}

class _SliderPainter extends CustomPainter {
  const _SliderPainter({
    required this.apDp,
    required this.fraction,
    required this.enabled,
  });

  final double apDp;
  final double fraction;
  final bool enabled;

  @override
  void paint(Canvas canvas, Size size) {
    final thumbW = PixelSlider.thumbWidthAp * apDp;
    final thumbH = PixelSlider.thumbHeightAp * apDp;
    final trackH = PixelSlider.trackHeightAp * apDp;
    final cy = size.height / 2;
    // trilha alinhada à grade: topo em múltiplo inteiro de ap
    final trackTop = ((cy - trackH / 2) / apDp).round() * apDp;
    final track = Rect.fromLTWH(0, trackTop, size.width, trackH);
    paintPixelPanel(
      canvas,
      track,
      apDp: apDp,
      style: const PixelPanelStyle(
        fill: LimiarColors.felt900,
        highlight: LimiarColors.felt800,
        shadow: LimiarColors.abyss,
      ),
      pressed: true,
    );
    final run = size.width - thumbW;
    final thumbLeft = ((fraction * run) / apDp).round() * apDp;
    if (enabled && thumbLeft > 0) {
      // trecho preenchido, dentro da moldura da trilha
      final inset = apDp * 2;
      final fillRect = Rect.fromLTRB(
        inset,
        track.top + inset,
        math.max(inset, thumbLeft + thumbW / 2),
        track.bottom - inset,
      );
      if (fillRect.width > 0 && fillRect.height > 0) {
        canvas.drawRect(
          fillRect,
          Paint()
            ..color = LimiarColors.gold700
            ..isAntiAlias = false,
        );
      }
    }
    final thumbTop = ((cy - thumbH / 2) / apDp).round() * apDp;
    paintPixelPanel(
      canvas,
      Rect.fromLTWH(thumbLeft, thumbTop, thumbW, thumbH),
      apDp: apDp,
      style: enabled ? PixelPanelStyle.primary : PixelPanelStyle.disabled,
    );
  }

  @override
  bool shouldRepaint(_SliderPainter old) =>
      old.apDp != apDp || old.fraction != fraction || old.enabled != enabled;
}
