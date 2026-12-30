/// Barra superior (`docs/05` §4): voltar, sala e ante. Os botões de som e ajustes ficam no
/// [trailing] (M3-T10: `TableTopBarActions`).
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import '../../lobby/clareira.dart' show DigitText;
import '../widgets/clareira.dart';

/// Chave do botão voltar (alvo de toque de 48 dp).
const Key kTableBackKey = Key('table-back');

class TableTopBar extends StatelessWidget {
  const TableTopBar({
    super.key,
    required this.title,
    this.onBack,
    this.trailing,
    this.trailingSlots = 1,
  }) : assert(trailingSlots >= 1);

  /// "Ante 10".
  final String title;

  /// Sair da mesa (`LeaveTable`). `null` desabilita (saindo).
  final VoidCallback? onBack;

  /// Botões à direita (som, ajustes).
  final Widget? trailing;

  /// Quantos alvos de toque de 48 dp o [trailing] ocupa. A esquerda reserva a mesma largura para
  /// o título continuar centrado.
  final int trailingSlots;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final side = math.max(kMinTouchTargetDp, grid.toDp(16));
    final sideBox = side * trailingSlots;
    return Padding(
      padding: EdgeInsets.symmetric(horizontal: grid.toDp(Spacing.s1)),
      child: Row(
        children: <Widget>[
          SizedBox(
            width: sideBox,
            child: Align(
              alignment: Alignment.centerLeft,
              child: Semantics(
                button: true,
                enabled: onBack != null,
                label: 'Sair da mesa',
                excludeSemantics: true,
                child: GestureDetector(
                  key: kTableBackKey,
                  behavior: HitTestBehavior.opaque,
                  onTap: onBack,
                  child: SizedBox(
                    width: side,
                    height: side,
                    child: Center(
                      child: Transform.flip(
                        flipX: true, // o sprite aponta para a direita
                        child: ClareiraIcon(
                          'seta',
                          sizeAp: 12,
                          dimmed: onBack == null,
                        ),
                      ),
                    ),
                  ),
                ),
              ),
            ),
          ),
          Expanded(
            child: Center(
              child: FittedBox(
                fit: BoxFit.scaleDown,
                child: DigitText(
                  title,
                  key: const Key('table-title'),
                  maxLines: 1,
                  style: Clareira.text(17),
                ),
              ),
            ),
          ),
          SizedBox(width: sideBox, height: side, child: trailing),
        ],
      ),
    );
  }
}
