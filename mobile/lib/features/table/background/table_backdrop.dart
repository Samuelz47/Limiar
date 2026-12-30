/// Fundo da mesa: o cenário animado do tema equipado, com a mesa desenhada nele, e o clarão dos
/// eventos (estouro, vitória) entre o cenário e a interface.
library;

import 'dart:io' show Platform;

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';

import '../../../core/scenery.dart';
import '../fx/table_fx.dart';

class TableBackdrop extends StatelessWidget {
  const TableBackdrop({super.key, required this.sku, required this.child});

  /// Tema equipado (`theme_*`).
  final String sku;
  final Widget child;

  /// O cenário se repete sem fim e o `pumpAndSettle` dos testes nunca terminaria.
  static final bool _inFlutterTest =
      !kIsWeb && Platform.environment.containsKey('FLUTTER_TEST');

  @override
  Widget build(BuildContext context) {
    final pulse = FxScope.maybeOf(context)?.pulse;
    return Stack(
      fit: StackFit.expand,
      children: <Widget>[
        RepaintBoundary(
          child: Scenery(scene: sceneForTheme(sku), animate: !_inFlutterTest),
        ),
        if (pulse != null)
          IgnorePointer(
            child: ValueListenableBuilder<FeltPulse>(
              valueListenable: pulse,
              builder: (context, p, _) => p.value <= 0
                  ? const SizedBox.shrink()
                  : ColoredBox(
                      color: p.color.withValues(
                        alpha: p.value.clamp(0.0, 1.0) * 0.6,
                      ),
                    ),
            ),
          ),
        child,
      ],
    );
  }
}
