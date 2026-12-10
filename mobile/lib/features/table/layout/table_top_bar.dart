/// Barra superior (`docs/05` §4): voltar, sala e ante. Os botões de som e ajustes ficam no
/// [trailing] (M3-T10: `TableTopBarActions`).
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../core/pixel/pixel.dart';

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

  /// "NOVATO · ANTE 10".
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
                      child: CustomPaint(
                        size: Size.square(grid.toDp(14)),
                        painter: _ArrowPainter(
                          apDp: grid.ap,
                          color: onBack == null
                              ? LimiarColors.text500
                              : LimiarColors.text100,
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
                child: Text(
                  title,
                  key: const Key('table-title'),
                  maxLines: 1,
                  style: LimiarText.label,
                ),
              ),
            ),
          ),
          SizedBox(
            width: sideBox,
            height: side,
            child: trailing,
          ),
        ],
      ),
    );
  }
}

/// Seta para a esquerda: 7×7 pixels de glifo, 2 ap cada (14 ap).
class _ArrowPainter extends CustomPainter {
  const _ArrowPainter({required this.apDp, required this.color});

  final double apDp;
  final Color color;

  static const List<String> _rows = <String>[
    '...X...',
    '..XX...',
    '.XXXXXX',
    'XXXXXXX',
    '.XXXXXX',
    '..XX...',
    '...X...',
  ];

  @override
  void paint(Canvas canvas, Size size) {
    final paint = Paint()
      ..color = color
      ..isAntiAlias = false;
    final px = apDp * 2;
    for (var y = 0; y < _rows.length; y++) {
      for (var x = 0; x < _rows[y].length; x++) {
        if (_rows[y][x] == 'X') {
          canvas.drawRect(Rect.fromLTWH(x * px, y * px, px, px), paint);
        }
      }
    }
  }

  @override
  bool shouldRepaint(_ArrowPainter old) =>
      old.apDp != apDp || old.color != color;
}
